using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Sandbox;
using CrysisMount.Hud;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	/// <summary>
	/// The game's mode change readout (libs/ui/hud_suitmodeoverlay.gfx): it plays its "open" run when a mode is
	/// taken and its "warning" run when energy runs low.
	/// </summary>
	const string OverlayFile = "libs/ui/hud_suitmodeoverlay.gfx";

	MovieScreen _overlay;
	RealTimeSince _sinceOverlay = 100f;

	/// <summary>The game's own flow graph for each mode's change of picture, from libs/materialeffects/flowgraphs.</summary>
	static string EffectFile( SuitMode mode ) => mode switch
	{
		SuitMode.Guard => "libs/materialeffects/flowgraphs/suit_armormode.xml",
		SuitMode.Dash => "libs/materialeffects/flowgraphs/suit_speedmode.xml",
		SuitMode.Force => "libs/materialeffects/flowgraphs/suit_strengthmode.xml",
		_ => "libs/materialeffects/flowgraphs/suit_cloakmode.xml",
	};

	/// <summary>The game's spoken line for each mode, from languages/dialog/suit.</summary>
	static string ModeLine( SuitMode mode ) => mode switch
	{
		SuitMode.Guard => "suit_maximum_armor",
		SuitMode.Dash => "suit_maximum_speed",
		SuitMode.Force => "suit_maximum_strength",
		_ => "suit_full_cloak_on",
	};

	/// <summary>
	/// One setting of the game's picture as a flow graph moves it over time: straight runs from one value to the
	/// next, one after the other, starting from where the graph starts and resting at <see cref="Rest"/>.
	/// </summary>
	sealed class Track
	{
		public string Setting;
		public float Rest;
		public readonly List<(float Start, float Length, float From, float To)> Runs = new();

		public float End => Runs.Count == 0 ? 0f : Runs.Max( x => x.Start + x.Length );

		public float At( float time )
		{
			float value = Rest;
			foreach ( var run in Runs.OrderBy( x => x.Start ) )
			{
				if ( time < run.Start ) break;
				value = run.Length <= 0f || time >= run.Start + run.Length ? run.To : run.From + ( run.To - run.From ) * ( ( time - run.Start ) / run.Length );
			}
			return value;
		}
	}

	/// <summary>
	/// A flow graph of the game's picture effects as this mount plays it: the settings it moves, and the shake of the
	/// view and the jolt of the HUD it starts, if it starts one.
	/// </summary>
	sealed class Effect
	{
		public readonly List<Track> Tracks = new();
		public float End => MathF.Max( Tracks.Count == 0 ? 0f : Tracks.Max( x => x.End ), FadePicture is null ? 0f : FadeStart + FadeLength );

		/// <summary>Camera:ViewShake: how far the view is thrown (metres), how often it changes way, for how long.</summary>
		public float ShakeShift, ShakeFrequency, ShakeLength;

		/// <summary>Image:EffectCondensation: how much clearer the middle of the misted visor stays.</summary>
		public float MistCentre = 5f;

		/// <summary>HUD:InterferenceEffect: how far the HUD is thrown about, how much it is torn, and how fast that dies away.</summary>
		public float JoltDisplacement, JoltDistortion, JoltDecay;

		/// <summary>
		/// CrysisFX:ScreenFader: a picture laid over the whole screen in a colour, which fades away from full over
		/// <see cref="FadeLength"/> seconds once its fade in starts at <see cref="FadeStart"/>.
		/// </summary>
		public string FadePicture;
		public Color FadeColor = Color.White;
		public float FadeStart, FadeLength;
	}

	static readonly Dictionary<string, Effect> _effects = new();

	/// <summary>The game's flow graph for the picture while armour soaks up a hit, from libs/materialeffects/flowgraphs.</summary>
	const string ArmourHitFile = "libs/materialeffects/flowgraphs/player_damage_armormode.xml";

	static List<Track> EffectOf( SuitMode mode ) => EffectIn( EffectFile( mode ) ).Tracks;

	/// <summary>
	/// Read one of the game's effect flow graphs: every setting of an image node that something drives, and the runs
	/// that drive it. A run starts when the graph starts, when the run before it is done, or when a delay it waits on
	/// is over, as the graph's links say. A number set outright counts as a run of no length.
	/// </summary>
	static Effect EffectIn( string file )
	{
		if ( _effects.TryGetValue( file, out var known ) ) return known;

		var effect = new Effect();
		var tracks = effect.Tracks;
		_effects[file] = effect;

		var data = GameMount.Current?.ReadFile( file );
		if ( data is null ) return effect;

		try
		{
			var text = System.Text.Encoding.UTF8.GetString( data );

			static Dictionary<string, string> Attributes( string tag )
			{
				var found = new Dictionary<string, string>( StringComparer.Ordinal );
				foreach ( Match a in Regex.Matches( tag, @"([\w:]+)=""([^""]*)""" ) ) found[a.Groups[1].Value] = a.Groups[2].Value;
				return found;
			}

			// Each node with its kind and the values set on its inputs.
			var nodes = new Dictionary<string, (string Kind, Dictionary<string, string> Inputs)>();
			foreach ( Match m in Regex.Matches( text, @"<Node\s([^>]*)>\s*(?:<Inputs\s*([^>]*?)/?>)?" ) )
			{
				var node = Attributes( m.Groups[1].Value );
				if ( node.TryGetValue( "Id", out var id ) )
					nodes[id] = (node.GetValueOrDefault( "Class", "" ), Attributes( m.Groups[2].Value ));
			}

			var links = new List<(string In, string PortIn, string Out, string PortOut)>();
			foreach ( Match m in Regex.Matches( text, @"<Edge\s([^>]*?)/?>" ) )
			{
				var edge = Attributes( m.Groups[1].Value );
				if ( edge.GetValueOrDefault( "enabled" ) == "0" ) continue;
				links.Add( (edge.GetValueOrDefault( "nodeIn" ), edge.GetValueOrDefault( "portIn" ), edge.GetValueOrDefault( "nodeOut" ), edge.GetValueOrDefault( "portOut" )) );
			}

			string Kind( string id ) => id is not null && nodes.TryGetValue( id, out var node ) ? node.Kind : "";
			float Input( string id, string name, float otherwise )
			{
				string value = id is not null && nodes.TryGetValue( id, out var node ) ? node.Inputs.GetValueOrDefault( name ) : null;
				return float.TryParse( value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number ) ? number : otherwise;
			}

			// When each run starts: with the graph, when the run that starts it is done, or when a delay runs out.
			var starts = new Dictionary<string, float>();
			float StartOf( string id, int depth )
			{
				if ( starts.TryGetValue( id, out var known ) ) return known;
				if ( depth > 16 ) return 0f;
				float start = 0f;
				foreach ( var link in links.Where( x => x.In == id && ( x.PortIn == "Start" || x.PortIn == "set" || x.PortIn == "in" ) ) )
				{
					var kind = Kind( link.Out );
					if ( kind == "Interpol:Float" && link.PortOut == "Done" )
						start = StartOf( link.Out, depth + 1 ) + Input( link.Out, "Time", 0f );
					else if ( kind == "Time:Delay" && link.PortOut == "out" )
						start = StartOf( link.Out, depth + 1 ) + Input( link.Out, "delay", 0f );
				}
				return starts[id] = start;
			}

			// The runs that drive a port, through any "any of" nodes between them.
			IEnumerable<string> RunsInto( string id, string port, int depth )
			{
				if ( depth > 8 ) yield break;
				foreach ( var link in links.Where( x => x.In == id && ( port is null || x.PortIn == port ) ) )
				{
					var kind = Kind( link.Out );
					if ( kind == "Interpol:Float" && link.PortOut == "Value" ) yield return link.Out;
					else if ( kind == "Math:SetNumber" && link.PortOut == "out" ) yield return link.Out;
					else if ( kind == "Logic:Any" )
						foreach ( var run in RunsInto( link.Out, null, depth + 1 ) ) yield return run;
				}
			}

			foreach ( var id in nodes.Keys )
			{
				if ( !Kind( id ).StartsWith( "Image:" ) ) continue;
				foreach ( var port in links.Where( x => x.In == id ).Select( x => x.PortIn ).Distinct() )
				{
					var track = new Track { Setting = port, Rest = Input( id, port, 0f ) };
					foreach ( var run in RunsInto( id, port, 0 ).Distinct() )
					{
						if ( Kind( run ) == "Math:SetNumber" )
						{
							float set = Input( run, "in", 0f );
							track.Runs.Add( (StartOf( run, 0 ), 0f, set, set) );
						}
						else track.Runs.Add( (StartOf( run, 0 ), Input( run, "Time", 0f ), Input( run, "StartValue", 0f ), Input( run, "EndValue", 0f )) );
					}
					if ( track.Runs.Count > 0 ) tracks.Add( track );
				}
			}

			// Ends the graph leaves loose: an "any of" node whose runs lead nowhere, and an image node nothing drives.
			// The game's suit graphs leave the colour fringe of the cloak so; each loose end goes to the loose image
			// node in the graph's own order, on the setting the node names as its amount.
			var looseEnds = nodes.Keys.Where( id => Kind( id ) == "Logic:Any" && !links.Any( x => x.Out == id ) && RunsInto( id, null, 0 ).Any() ).ToList();
			var looseImages = nodes.Keys.Where( id => Kind( id ).StartsWith( "Image:" ) && !links.Any( x => x.In == id ) ).ToList();
			for ( int i = 0; i < Math.Min( looseEnds.Count, looseImages.Count ); i++ )
			{
				var image = looseImages[i];
				var setting = nodes[image].Inputs.Keys.FirstOrDefault( x => x.EndsWith( "Amount", StringComparison.OrdinalIgnoreCase ) )
					?? nodes[image].Inputs.Keys.FirstOrDefault( x => x != "Enabled" );
				if ( setting is null ) continue;
				var track = new Track { Setting = setting, Rest = Input( image, setting, 0f ) };
				foreach ( var run in RunsInto( looseEnds[i], null, 0 ).Distinct() )
					track.Runs.Add( (StartOf( run, 0 ), Input( run, "Time", 0f ), Input( run, "StartValue", 0f ), Input( run, "EndValue", 0f )) );
				if ( track.Runs.Count > 0 ) tracks.Add( track );
			}

			// The flash of the game's picture over the screen. Its fade in waits on a delay that the graph gives no
			// start of its own: it counts from when the graph starts.
			foreach ( var id in nodes.Keys.Where( x => Kind( x ) == "CrysisFX:ScreenFader" ) )
			{
				var fadeIn = links.FirstOrDefault( x => x.In == id && x.PortIn == "FadeIn" );
				if ( fadeIn.Out is null ) continue;
				float start = StartOf( fadeIn.Out, 0 ) + ( Kind( fadeIn.Out ) == "Time:Delay" ? Input( fadeIn.Out, "delay", 0f ) : 0f );
				var picture = nodes[id].Inputs.GetValueOrDefault( "tex_TextureName" );
				if ( string.IsNullOrWhiteSpace( picture ) ) continue;
				effect.FadePicture = System.IO.Path.ChangeExtension( picture, ".dds" );
				effect.FadeStart = start;
				effect.FadeLength = Input( id, "FadeInTime", 0.3f );
				var colour = nodes[id].Inputs.GetValueOrDefault( "color_FadeColor", "1,1,1" ).Split( ',' );
				float Part( int i ) => i < colour.Length && float.TryParse( colour[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : 1f;
				effect.FadeColor = new Color( Part( 0 ), Part( 1 ), Part( 2 ) );
			}

			// What the graph starts besides the picture: a shake of the view, a jolt of the HUD.
			foreach ( var id in nodes.Keys )
			{
				if ( Kind( id ) == "Camera:ViewShake" )
				{
					var shift = nodes[id].Inputs.GetValueOrDefault( "Shift", "0" ).Split( ',' );
					effect.ShakeShift = float.TryParse( shift[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var s ) ? s : 0f;
					effect.ShakeFrequency = Input( id, "Frequency", 10f );
					effect.ShakeLength = Input( id, "Duration", 0.5f );
				}
				else if ( Kind( id ) == "Image:EffectCondensation" )
				{
					effect.MistCentre = Input( id, "ScreenCondensation_CenterAmount", 5f );
				}
				else if ( Kind( id ) == "HUD:InterferenceEffect" )
				{
					effect.JoltDisplacement = Input( id, "Displacement", 0f );
					effect.JoltDistortion = Input( id, "Distortion", 0f );
					effect.JoltDecay = Input( id, "Decay", 4f );
				}
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't read the suit effect {file}: {e.Message}" );
		}

		return effect;
	}

	RealTimeSince _sinceArmourHit = 100f;

	/// <summary>How far the HUD is thrown this frame by the game's interference after a hit, in pixels of the screen.</summary>
	Vector2 _hudJolt;

	/// <summary>A tear of the HUD this frame, 0 to 1: it is drawn fainter by so much.</summary>
	float _hudTear;

	/// <summary>
	/// Armour soaked up a hit: the game's flow graph for it plays (the picture darkens and flashes, the view shakes and
	/// the HUD jolts with interference).
	/// </summary>
	void PlayArmourHit()
	{
		_sinceArmourHit = 0f;
		var effect = EffectIn( ArmourHitFile );
		var camera = Scene.Camera;
		if ( effect.ShakeShift > 0f && camera.IsValid() )
			CameraEffectSystem.Get( Scene )?.AddShake( camera, effect.ShakeShift * GameMount.Scale, effect.ShakeFrequency, effect.ShakeLength );
	}

	SuitMode _effectMode;
	RealTimeSince _sinceEffect = 100f;
	ColorAdjustments _adjust;
	ChromaticAberration _shift;
	Sharpen _sharpen;
	ScreenMist _mist;

	/// <summary>Start the game's change of picture, readout and spoken line for a mode just taken.</summary>
	void PlayModeChange( SuitMode mode )
	{
		_effectMode = mode;
		_sinceEffect = 0f;

		_overlay ??= MovieScreen.Open( OverlayFile );
		if ( _overlay is not null )
		{
			// The readout and the panel inside it each wait on their own first frame until the game starts them.
			_overlay.Root.Find( "SuitModeOverlay" )?.Clip?.GotoLabel( "open", true );
			_overlay.Root.Find( "SuitModeOverlay/Overlay" )?.Clip?.GotoLabel( "open", true );
			_overlay.Root.Find( "SuitModeOverlay/Overlay/Percent" )?.Clip?.GotoLabel( "on", true );
			_overlay.Touch();
		}
		_sinceOverlay = 0f;

		PlayVoice( ModeLine( mode ) );
	}

	/// <summary>Energy has run low: the game's readout plays its warning and the suit says so.</summary>
	void PlayLowEnergy()
	{
		_overlay ??= MovieScreen.Open( OverlayFile );
		_overlay?.Root.Find( "SuitModeOverlay" )?.Clip?.GotoLabel( "warning", true );
		_sinceOverlay = 0f;
		PlayVoice( "suit_energy_critical" );
	}

	/// <summary>
	/// Lay the running change of picture on the view, setting by setting as the game's graph moves them. The
	/// colour settings tint the whole view by how far the graph takes them; saturation and colour fringes go to the
	/// engine's own effects of those names; the misted visor goes through the game's own droplet picture.
	/// </summary>
	void DrawModeEffects()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		float saturation = 1f, brightness = 1f, contrast = 1f, fringe = 0f, sharpen = 0f, mist = 0f, mistCentre = 5f;
		bool running = false;

		// The mode change and an armour hit can run at once; their settings are laid one on the other.
		var playing = new List<(Effect Effect, float Time)> { (EffectIn( EffectFile( _effectMode ) ), _sinceEffect) };
		playing.Add( (EffectIn( ArmourHitFile ), _sinceArmourHit) );

		_hudJolt = Vector2.Zero;
		_hudTear = 0f;
		foreach ( var (effect, time) in playing )
		{
			if ( ( effect.Tracks.Count == 0 && effect.FadePicture is null ) || time > effect.End + 0.05f ) continue;
			running = true;

			// The game's picture flashed over the screen, fading away.
			if ( effect.FadePicture is not null && time >= effect.FadeStart )
			{
				float left = 1f - ( time - effect.FadeStart ) / MathF.Max( effect.FadeLength, 0.01f );
				var picture = left > 0f ? GameMount.Current?.LoadTexture( effect.FadePicture, false ) : null;
				if ( picture is not null )
					camera.Hud.DrawTexture( picture, new Rect( 0f, 0f, Screen.Width, Screen.Height ), effect.FadeColor.WithAlpha( left ) );
			}
			foreach ( var track in effect.Tracks )
			{
				float value = track.At( time );
				switch ( track.Setting )
				{
					case "Global_User_ColorC": Tint( camera, value, new Color( 1f, 0f, 0f ), new Color( 0f, 1f, 1f ) ); break;
					case "Global_User_ColorM": Tint( camera, value, new Color( 0f, 1f, 0f ), new Color( 1f, 0f, 1f ) ); break;
					case "Global_User_ColorY": Tint( camera, value, new Color( 0f, 0f, 1f ), new Color( 1f, 1f, 0f ) ); break;
					case "Global_User_ColorK": Tint( camera, value, Color.White, Color.Black ); break;
					case "Global_User_Saturation": saturation *= value; break;
					case "Global_User_Brightness": brightness *= value; break;
					case "Global_User_Contrast": contrast *= value; break;
					case "FilterChromaShift_User_Amount": fringe = MathF.Max( fringe, value ); break;
					case "FilterSharpening_Amount": sharpen = MathF.Max( sharpen, value - 1f ); break;
					case "ScreenCondensation_Amount":
						if ( value > mist ) { mist = value; mistCentre = effect.MistCentre; }
						break;
					// The game's alien interference is not the visor's: it is left out.
				}
			}

			// The HUD thrown about and torn, dying away as fast as the graph's decay says.
			if ( effect.JoltDisplacement > 0f )
			{
				float left = MathF.Exp( -effect.JoltDecay * time );
				if ( left > 0.01f )
				{
					float scale = Screen.Height / 768f;
					_hudJolt += new Vector2( Random.Shared.Float( -1f, 1f ), Random.Shared.Float( -1f, 1f ) ) * effect.JoltDisplacement * left * scale;
					_hudTear = MathF.Max( _hudTear, Math.Clamp( effect.JoltDistortion / 40f, 0f, 1f ) * left * Random.Shared.Float( 0.3f, 1f ) );
				}
			}
		}

		if ( running && sharpen > 0.001f )
		{
			if ( !_sharpen.IsValid() )
			{
				_sharpen = camera.GameObject.Components.Create<Sharpen>();
				_sharpen.Flags |= ComponentFlags.NotSaved | ComponentFlags.Hidden;
			}
			// The game's amount counts from 1 (no change); the engine's scale from 0.
			_sharpen.Scale = Math.Clamp( sharpen * 0.25f, 0f, 2f );
		}
		else if ( _sharpen.IsValid() )
		{
			_sharpen.Destroy();
			_sharpen = null;
		}

		bool adjusting = running && ( saturation != 1f || brightness != 1f || contrast != 1f );
		if ( adjusting )
		{
			if ( !_adjust.IsValid() )
			{
				_adjust = camera.GameObject.Components.Create<ColorAdjustments>();
				_adjust.Flags |= ComponentFlags.NotSaved | ComponentFlags.Hidden;
			}
			_adjust.Saturation = saturation;
			_adjust.Brightness = brightness;
			_adjust.Contrast = contrast;
		}
		else if ( _adjust.IsValid() )
		{
			_adjust.Destroy();
			_adjust = null;
		}

		if ( running && fringe > 0.001f )
		{
			if ( !_shift.IsValid() )
			{
				_shift = camera.GameObject.Components.Create<ChromaticAberration>();
				_shift.Flags |= ComponentFlags.NotSaved | ComponentFlags.Hidden;
			}
			_shift.Scale = fringe;
		}
		else if ( _shift.IsValid() )
		{
			_shift.Destroy();
			_shift = null;
		}

		if ( running && mist > 0.001f )
		{
			if ( !_mist.IsValid() )
			{
				_mist = camera.GameObject.Components.Create<ScreenMist>();
				_mist.Flags |= ComponentFlags.NotSaved | ComponentFlags.Hidden;
			}
			_mist.Amount = mist;
			_mist.Centre = mistCentre;
		}
		else if ( _mist.IsValid() )
		{
			_mist.Destroy();
			_mist = null;
		}

		// The game's readout, while it is playing one of its runs.
		if ( _overlay is not null && _sinceOverlay < 4f )
		{
			float scale = Screen.Height / 768f;
			var stage = new Rect( 512f - Screen.Width / scale * 0.5f, 0f, Screen.Width / scale, 768f );
			_overlay.Draw( camera.Hud, stage, new Rect( 0f, 0f, Screen.Width, Screen.Height ) );
		}
	}

	/// <summary>
	/// A colour setting of the game's picture: taking one of its four inks away shows as a wash of the light that
	/// ink would have held back, adding it as a wash of the ink itself.
	/// </summary>
	static void Tint( CameraComponent camera, float value, Color whenLess, Color whenMore )
	{
		float amount = Math.Clamp( MathF.Abs( value ), 0f, 1f );
		if ( amount < 0.002f ) return;
		var none = Vector4.Zero;
		camera.Hud.DrawRect( new Rect( 0f, 0f, Screen.Width, Screen.Height ), ( value < 0f ? whenLess : whenMore ).WithAlpha( amount ), none, none, Color.Transparent );
	}

	/// <summary>Take the change of picture off the camera.</summary>
	void ClearModeEffects()
	{
		if ( _adjust.IsValid() ) _adjust.Destroy();
		if ( _shift.IsValid() ) _shift.Destroy();
		if ( _sharpen.IsValid() ) _sharpen.Destroy();
		if ( _mist.IsValid() ) _mist.Destroy();
		_adjust = null;
		_shift = null;
		_sharpen = null;
	}

	/// <summary>One of the suit's spoken lines, from the game's spoken lines.</summary>
	void PlayVoice( string line )
	{
		if ( IsProxy || Application.IsDedicatedServer || GameMount.Current is null ) return;

		var file = SoundFile.Load( GameMount.Current.AssetPath( $"languages/dialog/suit/male/{line}.vsnd" ) );
		if ( !file.IsValid() ) return;

		var handle = Sound.PlayFile( file, 0.9f );
		if ( !handle.IsValid() ) return;
		handle.ListenLocal = true;
		handle.Position = Vector3.Forward * 10f;
	}
}
