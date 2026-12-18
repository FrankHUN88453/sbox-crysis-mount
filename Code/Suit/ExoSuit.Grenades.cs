using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using CrysisMount.Hud;
using CrysisMount.Weapons;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	/// <summary>
	/// The game's grenade warning (libs/ui/hud_grenadedetect.gfx): a marker over each grenade close by, with its kind
	/// and how far it is. It has three markers, so it shows the three closest.
	/// </summary>
	const string GrenadeAlertFile = "libs/ui/hud_grenadedetect.gfx";

	[ConVar( "crysis_grenade_warning", Help = "Show the game's grenade warning while the suit is worn" )]
	public static bool GrenadeWarning { get; set; } = true;

	/// <summary>The off hand's grenades the wearer carries, by the game's name for them.</summary>
	readonly Dictionary<string, int> _grenades = new( StringComparer.OrdinalIgnoreCase );
	int _grenadeChoice;
	bool _grenadesGiven;
	RealTimeSince _grenadeHeld;
	bool _holdingGrenade;
	RealTimeSince _sinceThrow = 100f;

	string GrenadeChoice => GrenadeKind.Thrown[Math.Clamp( _grenadeChoice, 0, GrenadeKind.Thrown.Length - 1 )];

	/// <summary>The kind of grenade in the off hand and how many are left, for the readout.</summary>
	(string Ammo, int Count) GrenadeInHand
	{
		get
		{
			GiveGrenades();
			return (GrenadeChoice, _grenades.GetValueOrDefault( GrenadeChoice ));
		}
	}

	/// <summary>A full load of each grenade the off hand throws, as many as the game's player carries.</summary>
	void GiveGrenades()
	{
		if ( _grenadesGiven || GameMount.Current is null ) return;
		_grenadesGiven = true;
		foreach ( var ammo in GrenadeKind.Thrown )
		{
			var kind = GrenadeKind.For( ammo );
			if ( kind is not null ) _grenades[ammo] = kind.Capacity;
		}
	}

	/// <summary>
	/// The off hand, keyed as the game keys it: G held and let go throws the grenade in hand, harder the longer it
	/// was held; Y takes the next kind that is left.
	/// </summary>
	void UpdateGrenades()
	{
		if ( IsProxy || !_player.IsValid() || _menuOpen ) return;
		GiveGrenades();

		if ( Input.Keyboard.Pressed( "y" ) )
		{
			for ( int i = 1; i <= GrenadeKind.Thrown.Length; i++ )
			{
				int next = ( _grenadeChoice + i ) % GrenadeKind.Thrown.Length;
				if ( _grenades.GetValueOrDefault( GrenadeKind.Thrown[next] ) <= 0 ) continue;
				_grenadeChoice = next;
				break;
			}
		}

		if ( Input.Keyboard.Pressed( "g" ) && _sinceThrow > 0.6f && _grenades.GetValueOrDefault( GrenadeChoice ) > 0 )
		{
			_holdingGrenade = true;
			_grenadeHeld = 0f;
		}

		if ( _holdingGrenade && !Input.Keyboard.Down( "g" ) )
		{
			_holdingGrenade = false;
			_sinceThrow = 0f;
			var kind = GrenadeKind.For( GrenadeChoice );
			if ( kind is null ) return;

			_grenades[GrenadeChoice] = _grenades.GetValueOrDefault( GrenadeChoice ) - 1;
			float held = Math.Clamp( _grenadeHeld / MathF.Max( kind.HoldDuration, 0.1f ), 0f, 1f );
			float strength = 1f + ( MathF.Max( kind.HoldMax, 1f ) - 1f ) * held * 0.35f;
			// Strength mode throws further, as the suit does in the game.
			if ( Mode == SuitMode.Force && Energy > 0f ) strength *= 1.4f;

			var eye = _player.EyeTransform;
			var way = ( eye.Rotation.Forward + Vector3.Up * 0.12f ).Normal;
			ThrowGrenade( GrenadeChoice, eye.Position + eye.Rotation.Forward * 20f + eye.Rotation.Left * 8f, way, strength );

			// None left of this kind: the hand goes on to a kind there is some of.
			if ( _grenades.GetValueOrDefault( GrenadeChoice ) <= 0 )
				for ( int i = 1; i < GrenadeKind.Thrown.Length; i++ )
				{
					int next = ( _grenadeChoice + i ) % GrenadeKind.Thrown.Length;
					if ( _grenades.GetValueOrDefault( GrenadeKind.Thrown[next] ) > 0 ) { _grenadeChoice = next; break; }
				}
		}
	}

	[Rpc.Host]
	void ThrowGrenade( string ammo, Vector3 from, Vector3 way, float strength )
	{
		MountedGrenade.Throw( Scene, ammo, from, way, strength, _player.IsValid() ? _player.GameObject : GameObject );
	}

	/// <summary>Give the wearer a full load of grenades again (as a supply would).</summary>
	public void RefillGrenades()
	{
		_grenadesGiven = false;
		GiveGrenades();
	}

	MovieScreen _grenadeAlert;
	readonly GameObject[] _alertShown = new GameObject[3];
	RealTimeSince _sinceThreatLook = 100f;
	readonly List<(GameObject Thing, string Ammo, float Reach)> _threats = new();

	/// <summary>
	/// What may go off close by: the game's grenades, and the sandbox's own grenades by their kind of component.
	/// The sandbox ones are not known to this mount by type, only by name.
	/// </summary>
	void FindThreats()
	{
		if ( _sinceThreatLook < 0.2f ) return;
		_sinceThreatLook = 0f;
		_threats.Clear();

		foreach ( var grenade in MountedGrenade.Live )
		{
			if ( !grenade.IsValid() ) continue;
			var kind = grenade.Kind;
			_threats.Add( (grenade.GameObject, grenade.Ammo, MathF.Max( kind?.Radius ?? 0f, 5f ) * GameMount.Scale) );
		}

		foreach ( var component in Scene.GetAllComponents<Component>() )
		{
			string type = component.GetType().Name;
			if ( type is not ("TimedExplosive" or "ImpactGrenade") ) continue;
			float reach = 256f;
			var property = TypeLibrary.GetType( component.GetType() )?.GetProperty( type == "TimedExplosive" ? "Radius" : "ExplosionRadius" );
			if ( property?.GetValue( component ) is float r ) reach = r;
			_threats.Add( (component.GameObject, "explosivegrenade", reach) );
		}
	}

	/// <summary>Mark the grenades close by, as the game does: over them on the screen, or at its edge when they are off it.</summary>
	void DrawGrenadeAlert( CameraComponent camera )
	{
		if ( !GrenadeWarning || !_player.IsValid() ) return;
		FindThreats();

		var eye = camera.WorldPosition;
		var close = _threats.Where( x => x.Thing.IsValid() )
			.Select( x => (x.Thing, x.Ammo, Distance: x.Thing.WorldPosition.Distance( eye )) )
			.Where( x => x.Distance < MathF.Max( _threats.First( t => t.Thing == x.Thing ).Reach * 1.5f, 10f * GameMount.Scale ) )
			.OrderBy( x => x.Distance ).Take( 3 ).ToList();

		if ( close.Count == 0 && _alertShown.All( x => x is null ) ) return;

		_grenadeAlert ??= MovieScreen.Open( GrenadeAlertFile );
		if ( _grenadeAlert is null ) return;

		float scale = Screen.Height / 768f;
		var stage = new Rect( 512f - Screen.Width / scale * 0.5f, 0f, Screen.Width / scale, 768f );

		for ( int slot = 0; slot < 3; slot++ )
		{
			var marker = _grenadeAlert.Root.Find( $"GrenadeDetect{slot + 1}" );
			if ( marker?.Clip is null ) continue;

			if ( slot >= close.Count )
			{
				marker.Hidden = true;
				_alertShown[slot] = null;
				continue;
			}

			var (thing, ammo, distance) = close[slot];
			marker.Hidden = false;

			// A grenade newly marked: the marker closes in on it as the game's does.
			if ( _alertShown[slot] != thing )
			{
				_alertShown[slot] = thing;
				marker.Clip.GotoLabel( "open", true );
			}

			// Where it is on the screen, kept inside the edge, and to the edge when it is behind.
			var at = thing.WorldPosition;
			var toward = at - eye;
			var pixel = camera.PointToScreenPixels( at );
			bool behind = Vector3.Dot( toward, camera.WorldRotation.Forward ) <= 0f;
			if ( behind )
			{
				var side = new Vector2( Vector3.Dot( toward, camera.WorldRotation.Right ), -Vector3.Dot( toward, camera.WorldRotation.Up ) );
				if ( side.Length < 0.001f ) side = new Vector2( 0f, 1f );
				pixel = new Vector2( Screen.Width, Screen.Height ) * 0.5f + side.Normal * Screen.Height;
			}
			float margin = 60f * scale;
			pixel = new Vector2( Math.Clamp( pixel.x, margin, Screen.Width - margin ), Math.Clamp( pixel.y, margin, Screen.Height - margin ) );

			// Pixels of the screen to the stage, in its twentieths of a pixel.
			marker.Matrix.Tx = ( stage.Left + pixel.x / scale ) * 20f;
			marker.Matrix.Ty = ( stage.Top + pixel.y / scale ) * 20f;

			// The words show once the marker has closed in, as the game's own script has it.
			bool words = marker.Clip.Frame >= 21;
			foreach ( var name in new[] { "GrenadeText", "TargetDistance" } )
			{
				var text = marker.Clip.Find( name );
				if ( text is null ) continue;
				text.Hidden = !words;
				if ( name == "GrenadeText" ) text.Text = GrenadeKind.For( ammo )?.Title ?? ammo.ToUpperInvariant();
				else
				{
					// The text box keeps the game's own colour and size for its number; only the number changes.
					text.Text = ( distance / GameMount.Scale ).ToString( "0.00", System.Globalization.CultureInfo.InvariantCulture ) + "M";
				}
			}
		}

		_grenadeAlert.Touch();
		_grenadeAlert.Draw( camera.Hud, stage, new Rect( 0f, 0f, Screen.Width, Screen.Height ) );
	}
}
