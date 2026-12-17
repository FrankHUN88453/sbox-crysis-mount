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

	static readonly Dictionary<SuitMode, List<Track>> _effects = new();

	/// <summary>
	/// Read a mode's flow graph: every setting of an image node that something drives, and the runs that drive it.
	/// A run starts when the graph starts or when the run before it is done, as the graph's links say.
	/// </summary>
	static List<Track> EffectOf( SuitMode mode )
	{
		if ( _effects.TryGetValue( mode, out var known ) ) return known;

		var tracks = new List<Track>();
		_effects[mode] = tracks;

		var data = GameMount.Current?.ReadFile( EffectFile( mode ) );
		if ( data is null ) return tracks;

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

			// When each run starts: with the graph, or when the run that starts it is done.
			var starts = new Dictionary<string, float>();
			float StartOf( string id, int depth )
			{
				if ( starts.TryGetValue( id, out var known ) ) return known;
				if ( depth > 16 ) return 0f;
				float start = 0f;
				foreach ( var link in links.Where( x => x.In == id && x.PortIn == "Start" ) )
				{
					if ( Kind( link.Out ) == "Interpol:Float" && link.PortOut == "Done" )
						start = StartOf( link.Out, depth + 1 ) + Input( link.Out, "Time", 0f );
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
						track.Runs.Add( (StartOf( run, 0 ), Input( run, "Time", 0f ), Input( run, "StartValue", 0f ), Input( run, "EndValue", 0f )) );
					if ( track.Runs.Count > 0 ) tracks.Add( track );
				}
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't read the suit effect {EffectFile( mode )}: {e.Message}" );
		}

		return tracks;
	}

	SuitMode _effectMode;
	RealTimeSince _sinceEffect = 100f;
	ColorAdjustments _adjust;
	ChromaticAberration _shift;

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
	/// engine's own effects of those names. The game's misted screen has no counterpart here and is left out.
	/// </summary>
	void DrawModeEffects()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		var tracks = EffectOf( _effectMode );
		float time = _sinceEffect;
		bool running = tracks.Count > 0 && time <= tracks.Max( x => x.End ) + 0.05f;

		float saturation = 1f, brightness = 1f, contrast = 1f, fringe = 0f;
		if ( running )
		{
			foreach ( var track in tracks )
			{
				float value = track.At( time );
				switch ( track.Setting )
				{
					case "Global_User_ColorC": Tint( camera, value, new Color( 1f, 0f, 0f ), new Color( 0f, 1f, 1f ) ); break;
					case "Global_User_ColorM": Tint( camera, value, new Color( 0f, 1f, 0f ), new Color( 1f, 0f, 1f ) ); break;
					case "Global_User_ColorY": Tint( camera, value, new Color( 0f, 0f, 1f ), new Color( 1f, 1f, 0f ) ); break;
					case "Global_User_ColorK": Tint( camera, value, Color.White, Color.Black ); break;
					case "Global_User_Saturation": saturation = value; break;
					case "Global_User_Brightness": brightness = value; break;
					case "Global_User_Contrast": contrast = value; break;
					case "FilterChromaShift_User_Amount": fringe = value; break;
				}
			}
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
		_adjust = null;
		_shift = null;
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
