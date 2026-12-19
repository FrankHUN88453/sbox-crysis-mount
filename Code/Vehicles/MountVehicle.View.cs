using System.Collections.Generic;
using System;
using System.Linq;
using CrysisMount.Formats;
using CrysisMount.Hud;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// What whoever sits in the vehicle sees: the game's own views of each seat, its eye at the place the game gives
/// or the camera behind as the game sets it, and the game's own vehicle readouts, read out of its movies.
/// </summary>
public sealed partial class MountVehicle
{
	/// <summary>Whether the one sitting here on this machine looks from behind rather than from the seat's own eye.</summary>
	public bool FromBehind { get; set; }

	BaseChair _mySeat;
	MovieScreen _statsScreen, _gunScreen;
	string _gunScreenFile;
	bool _screensTried;
	int _statsShows = int.MinValue, _gunShows = int.MinValue;

	/// <summary>The seat this machine's player sits in, if it is one of this vehicle's.</summary>
	BaseChair MySeat()
	{
		foreach ( var seat in AllSeats() )
		{
			if ( !seat.IsOccupied ) continue;
			var who = seat.GetOccupant();
			if ( who.IsValid() && !who.IsProxy ) return seat;
		}

		return null;
	}

	VehicleDefinition.Seat PlaceOf( BaseChair chair )
	{
		int i = Seats?.IndexOf( chair ) ?? -1;
		return _definition is not null && i >= 0 && i < _definition.Seats.Count ? _definition.Seats[i] : null;
	}

	protected override void OnPreRender()
	{
		if ( _definition is null ) return;

		_mySeat = MySeat();
		if ( !_mySeat.IsValid() )
		{
			FromBehind = false;
			return;
		}

		if ( Input.Pressed( "view" ) ) FromBehind = !FromBehind;

		var camera = Scene.Camera;
		var who = _mySeat.GetOccupant();
		if ( !camera.IsValid() || !who.IsValid() ) return;

		if ( FromBehind ) PlaceBehind( camera, who );
		else PlaceAtEye( camera, who );
		DrawScreens( camera, who );
		DrawWayOut( camera );
	}

	/// <summary>The game's camera behind the vehicle: held off and above the point it looks at, swung round with the look.</summary>
	void PlaceBehind( CameraComponent camera, PlayerController who )
	{
		var place = PlaceOf( _mySeat );
		var back = place?.BehindAt ?? new Vector3( -4.5f * GameMount.Scale, 0f, 1.5f * GameMount.Scale );
		var aim = place?.BehindAim ?? new Vector3( 0f, 0f, 0.5f * GameMount.Scale );

		// An aircraft is followed from further back and higher, clear of its rotor, as the game's flying camera is.
		if ( _definition?.Moves == VehicleDefinition.Movement.Air ) back += new Vector3( -9f * GameMount.Scale, 0f, 2.5f * GameMount.Scale );

		var look = who.EyeAngles.ToRotation();
		var turn = WorldRotation * Rotation.FromYaw( ( WorldRotation.Inverse * look ).Angles().yaw );

		// The offsets are reckoned from the vehicle's back and top, so that a long vehicle is seen whole.
		var solid = Components.Get<BoxCollider>();
		var box = solid.IsValid() ? BBox.FromPositionAndSize( solid.Center, solid.Scale ) : new BBox( -Vector3.One * 60f, Vector3.One * 60f );
		var top = WorldPosition + WorldRotation.Up * box.Maxs.z;
		var centre = top + turn * aim;
		var want = top + turn * ( back + Vector3.Backward * MathF.Max( -box.Mins.x, 0f ) );
		look = Rotation.LookAt( centre - want ) * Rotation.FromPitch( look.Angles().pitch * 0.5f );
		centre = top;

		// Kept in front of whatever is behind it.
		var tr = Scene.Trace.Ray( centre, want ).IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( who.GameObject ).WithoutTags( "trigger", "effect" ).Run();
		camera.WorldPosition = tr.Hit ? tr.HitPosition + tr.Normal * 8f : want;
		camera.WorldRotation = look;
	}

	/// <summary>
	/// The seat's own view: from the eye the game gives the seat, carried round with the gun where the game puts it on
	/// one, looking where its occupant looks.
	/// </summary>
	void PlaceAtEye( CameraComponent camera, PlayerController who )
	{
		var eye = _mySeat.EyePosition;
		if ( !eye.IsValid() ) return;
		camera.WorldPosition = eye.WorldPosition;
		camera.WorldRotation = who.EyeAngles.ToRotation();

		// The view leans with the vehicle as the game's seat view does, as far as the seat's view doesn't keep to the
		// horizon: looking where one looks, with the vehicle's up for up. A gunner's view leans fully, so the gun
		// before them stands straight whatever the ground does.
		var place = PlaceOf( _mySeat );
		if ( _definition?.Moves != VehicleDefinition.Movement.Air && place is not null && place.Level < 1f )
		{
			var forward = camera.WorldRotation.Forward;
			var up = Vector3.Lerp( WorldRotation.Up, Vector3.Up, place.Level ).Normal;
			if ( MathF.Abs( Vector3.Dot( forward, up ) ) < 0.98f ) camera.WorldRotation = Rotation.LookAt( forward, up );
		}

		// In an aircraft the view pitches and banks with it, as the game's cockpit view does; only a gun seat looks free.
		if ( _definition?.Moves == VehicleDefinition.Movement.Air && !( PlaceOf( _mySeat )?.Gunner ?? false ) )
		{
			var look = who.EyeAngles;
			camera.WorldRotation = WorldRotation * Rotation.From( look.pitch, look.yaw - WorldRotation.Angles().yaw, 0f );
		}
	}

	/// <summary>The key for getting out, kept small in the lower right corner, out of the way of the view and the sight.</summary>
	static void DrawWayOut( CameraComponent camera )
	{
		float scale = Screen.Height / 1080f;
		string key = ( Input.GetButtonOrigin( "use" ) ?? "use" ).ToUpperInvariant();
		var corner = new Vector2( Screen.Width - 40f * scale, Screen.Height - 40f * scale );
		camera.Hud.DrawText( $"[{key}]  GET OUT", 18f * scale, Color.White.WithAlpha( 0.8f ), corner, TextFlag.RightBottom );
	}

	static void Write( MovieClip root, string name, string words )
	{
		// A readout is a text field of that name, or a clip of that name holding its "Value" field.
		foreach ( var part in root.FindAll( name ) )
		{
			if ( part.Clip is null ) part.Text = words;
			else foreach ( var value in part.Clip.FindAll( "Value" ) ) if ( value.Clip is null ) value.Text = words;
		}
	}

	/// <summary>
	/// The game's readouts: the vehicle's speed and harm in its corner, and for whoever works a gun the sight with
	/// the turret's bearing, its tilt and how far off what it points at is.
	/// </summary>
	void DrawScreens( CameraComponent camera, PlayerController who )
	{
		if ( !_screensTried )
		{
			_screensTried = true;
			_statsScreen = MovieScreen.Open( "libs/ui/hud_vehiclestats.gfx" );
			_statsScreen?.Root.GotoLabel( StatsLabel(), false );
		}

		var turret = _turrets.FirstOrDefault( x => x.Chair == _mySeat );
		string gunFile = SightFile( turret );
		if ( gunFile != _gunScreenFile )
		{
			_gunScreenFile = gunFile;
			_gunScreen = gunFile is null ? null : MovieScreen.Open( gunFile );

			// The vehicle's own readout opens as the game opens it: its panels slide in, its sight starts up.
			if ( _gunScreen is not null )
			{
				foreach ( var panel in new[] { "VehicleStats", "VehicleHud" } )
					foreach ( var part in _gunScreen.Root.FindAll( panel ) ) part.Clip?.GotoLabel( "open", true );
				// The weapon slots keep the movie's own labels (GUN, CAL, MIS); only the vehicle's name is the game's to give.
				Write( _gunScreen.Root, "VehicleName", Title() );
			}
			_gunShows = int.MinValue;
			_instrumentRest.Clear();
		}

		float scale = Screen.Height / 768f;

		// Whoever works a gun has the game's crosshair where the barrel points: on what a round from its muzzle would
		// meet, so that it follows the gun as it swings round. A machine gun's wide one, a cannon's or a launcher's brackets.
		if ( turret is not null && !turret.Fixed && turret.Tip.IsValid() )
		{
			var gunned = GunOf( turret );
			string style = gunned is null ? "wide" : gunned.ProjectileSpeed > 0f ? "box" : "wide";
			var muzzle = Muzzle( turret );
			var line = Scene.Trace.Ray( muzzle, muzzle + turret.Tip.WorldRotation.Forward * 600f * GameMount.Scale )
				.IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( who.GameObject )
				.WithoutTags( "trigger", "effect", "viewmodel" ).Run();
			var lands = line.Hit ? line.HitPosition : line.EndPosition;
			var centre = new Vector2( Screen.Width * 0.5f, Screen.Height * 0.5f );
			if ( Vector3.Dot( lands - camera.WorldPosition, camera.WorldRotation.Forward ) > 0f )
			{
				var normal = camera.PointToScreenNormal( lands );
				centre = new Vector2( normal.x * Screen.Width, normal.y * Screen.Height );
			}
			Weapons.MountedWeapon.DrawGameCrosshairAt( camera, centre, Weapons.MountedWeapon.GameCrosshairFrames.GetValueOrDefault( style, 0 ), 1f );
		}

		if ( _gunScreen is not null )
		{
			// What the gun, or without one the look, points at and how far off it is; which way round it points from
			// the vehicle's nose, and how far up.
			var aim = turret is not null ? turret.Tip.WorldRotation : who.EyeAngles.ToRotation();
			var from = turret is not null ? turret.Tip.WorldPosition : camera.WorldPosition;
			var hit = Scene.Trace.Ray( from, from + aim.Forward * 40000f ).IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( who.GameObject ).WithoutTags( "trigger", "effect", "viewmodel" ).Run();
			int metres = hit.Hit ? (int)MathF.Round( hit.Distance / GameMount.Scale ) : 0;
			var relative = ( WorldRotation.Inverse * aim ).Angles();
			int bearing = (int)MathF.Round( ( relative.yaw % 360f + 360f ) % 360f );
			int tilt = (int)MathF.Round( -relative.pitch );

			// Looking from behind, the sight is put away; the panels stay.
			foreach ( var sight in _gunScreen.Root.FindAll( "VehicleHud" ) )
			{
				if ( sight.Hidden == FromBehind ) continue;
				sight.Hidden = FromBehind;
				_gunScreen.Touch();
			}
			foreach ( var name in new[] { "TargetDistance", "Rotation", "Attitude" } )
				foreach ( var part in _gunScreen.Root.FindAll( name ) ) part.Hidden = FromBehind;

			// How fast, how hurt, who is aboard and how far the gun is loaded again: the vehicle's own panels.
			float pace = Math.Clamp( MathF.Abs( Speed ) / MathF.Max( _definition.TopSpeed, 1f ), 0f, 1f );
			int speed = (int)MathF.Round( MathF.Abs( Speed ) / GameMount.Scale * 3.6f );
			int whole = Damage.IsValid() ? (int)MathF.Round( Math.Clamp( Damage.Hull, 0f, 1f ) * 100f ) : 100;
			var gun = turret is null ? null : GunOf( turret );
			float gap = 60f / Math.Clamp( gun?.RoundsPerMinute ?? 600f, 10f, 1200f );
			int loaded = turret is null ? 100 : (int)MathF.Round( Math.Clamp( turret.SinceShot / gap, 0f, 1f ) * 100f );
			int aboard = AllSeats().Take( 2 ).Select( ( x, i ) => x.IsOccupied ? 1 << i : 0 ).Sum();

			var below = Scene.Trace.Ray( WorldPosition, WorldPosition + Vector3.Down * 200000f ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "effect" ).Run();
			int height = below.Hit ? (int)MathF.Round( below.Distance / GameMount.Scale ) : 0;
			int heading = (int)MathF.Round( ( ( -WorldRotation.Angles().yaw ) % 360f + 360f ) % 360f ) % 360;

			var missiles = _turrets.FirstOrDefault( x => x.Chair == _mySeat && x.Secondary );
			if ( missiles is not null ) GunOf( missiles );
			var hurts = HurtParts();

			int shows = HashCode.Combine( metres, bearing, tilt, speed, whole, loaded, aboard,
				HashCode.Combine( height, heading, turret?.Ammo ?? -1, missiles?.Ammo ?? -1, string.Join( ',', hurts ),
					// Panels that open late bring fresh fields in, and a map reference moves: written again every quarter second.
					(int)( Time.Now * 4f ) ) );
			if ( shows != _gunShows )
			{
				_gunShows = shows;
				foreach ( var bar in _gunScreen.Root.FindAll( "SpeedBar" ) ) bar.Clip?.Hold( (int)MathF.Round( pace * 40f ) );
				foreach ( var bar in _gunScreen.Root.FindAll( "DamageBar" ) ) bar.Clip?.Hold( whole );
				foreach ( var bar in _gunScreen.Root.FindAll( "ReloadBar" ) ) bar.Clip?.Hold( loaded );
				Write( _gunScreen.Root, "BarText", speed.ToString() );

				// An aircraft's readout: how high above the ground, how fast, and which way the nose points.
				Write( _gunScreen.Root, "SpeedValue", speed.ToString() );
				Write( _gunScreen.Root, "AltValue", height.ToString() );
				// Where it is, as a map reference in degrees, minutes and seconds: a second of arc is some thirty metres.
				static string Arc( float metres, char hemisphere )
				{
					int seconds = (int)MathF.Abs( metres / 30.87f );
					return $"{seconds / 3600:00}° {seconds / 60 % 60:00}' {seconds % 60:00}\" {hemisphere}";
				}
				var spot = WorldPosition / GameMount.Scale;
				Write( _gunScreen.Root, "DegreeN", Arc( spot.x, spot.x >= 0f ? 'N' : 'S' ) );
				Write( _gunScreen.Root, "DegreeW", Arc( spot.y, spot.y >= 0f ? 'W' : 'E' ) );

				// Rounds left of what the gun and the rockets carry; a gun that never runs dry shows no count.
				Write( _gunScreen.Root, "GunAmmo", turret is null || turret.Ammo < 0 ? "" : $"{turret.Ammo} / {turret.Carried}" );
				Write( _gunScreen.Root, "MisAmmo", missiles is null || missiles.Ammo < 0 ? "" : $"{missiles.Ammo} / {missiles.Carried}" );

				ShowHurt( _gunScreen, hurts, whole );
				var seats = AllSeats().ToList();
				for ( int i = 0; i < 2; i++ )
					foreach ( var user in _gunScreen.Root.FindAll( $"User{i + 1}" ) )
						user.Clip?.GotoLabel( i >= seats.Count ? "off" : seats[i] == _mySeat ? "user" : seats[i].IsOccupied ? "on" : "off", false );
				// In the movie's own number formats: "0000.00 M", "000.00" and "00.0".
				Write( _gunScreen.Root, "TargetDistance", hit.Hit ? $"{hit.Distance / GameMount.Scale:0000.00} M" : "----.-- M" );
				Write( _gunScreen.Root, "Rotation", $"{bearing:000.00}" );
				Write( _gunScreen.Root, "Attitude", $"{tilt:00.0}" );
				_gunScreen.Touch();
			}

			// A wide stage, laid over the whole height of the screen and centred across it.
			float wide = _gunScreen.Movie.Width / 20f, high = _gunScreen.Movie.Height / 20f;
			float k = Screen.Height / high;
			DriveInstruments( _gunScreen, camera, turret, new Rect( ( Screen.Width - wide * k ) * 0.5f, 0f, wide * k, high * k ), k, height );
			_gunScreen.Draw( camera.Hud, new Rect( 0f, 0f, wide, high ), new Rect( ( Screen.Width - wide * k ) * 0.5f, 0f, wide * k, high * k ) );
		}

		// The plain readout of speed and harm only where the vehicle has no readout of its own.
		if ( _statsScreen is not null && _gunScreen is null )
		{
			int speed = (int)MathF.Round( MathF.Abs( Speed ) / GameMount.Scale * 3.6f );
			int harm = Damage.IsValid() ? (int)MathF.Round( ( 1f - Damage.Hull ) * 100f ) : 0;
			int shows = HashCode.Combine( speed, harm );
			if ( shows != _statsShows )
			{
				_statsShows = shows;
				Write( _statsScreen.Root, "SpeedValue", speed.ToString() );
				Write( _statsScreen.Root, "DamageValue", harm.ToString() );
				_statsScreen.Touch();
			}

			// A stage 1024 by 768, its readout in the lower right, laid against the screen's right edge.
			float wide = _statsScreen.Movie.Width / 20f, high = _statsScreen.Movie.Height / 20f;
			_statsScreen.Draw( camera.Hud, new Rect( 0f, 0f, wide, high ), new Rect( Screen.Width - wide * scale, 0f, wide * scale, high * scale ) );
		}
	}

	string Title() => string.Join( ' ', ( _definition?.Name ?? "" ).Replace( '_', ' ' ).Split( ' ', StringSplitOptions.RemoveEmptyEntries ).Select( x => char.ToUpperInvariant( x[0] ) + x[1..] ) );

	/// <summary>Which of the vehicles the game's readout has a page for this one is.</summary>
	string StatsLabel()
	{
		string name = ( _definition?.Name ?? "" ).ToLowerInvariant();
		if ( name.Contains( "aaa" ) ) return "AAA";
		if ( name.Contains( "tank" ) ) return "US ASIAN TANK";
		if ( name.Contains( "apc" ) ) return "US_APC";
		if ( name.Contains( "truck" ) ) return "Truck";
		if ( name.Contains( "car" ) || name.Contains( "taxi" ) ) return "Civ_Car";
		return "LTV";
	}

	/// <summary>
	/// The vehicle's own readout among the game's: each kind has its own movie. On a vehicle whose own one belongs to
	/// its main gun, the machine gun on top has the light one.
	/// </summary>
	string SightFile( Turret turret )
	{
		string name = ( _definition?.Name ?? "" ).ToLowerInvariant();
		string kind = name.Contains( "aaa" ) ? "aaa"
			: name.Contains( "tank" ) ? "tank"
			: name.Contains( "apc" ) ? "apc"
			: name.Contains( "ltv" ) ? "ltv"
			: name.Contains( "hover" ) ? "hover"
			: name.Contains( "heli" ) ? "heli"
			: name.Contains( "vtol" ) ? "vtol"
			: name.Contains( "boat" ) ? ( name.Contains( "civ" ) || name.Contains( "small" ) ? "boatciv" : "boat" )
			: "truck";
		if ( turret is not null && turret.Chair != Seat && kind is "tank" or "aaa" or "apc" ) kind = "ltv";

		string file = $"libs/ui/hud_{kind}.gfx";
		return GameMount.Current?.FileExists( file ) == true ? file : null;
	}
}
