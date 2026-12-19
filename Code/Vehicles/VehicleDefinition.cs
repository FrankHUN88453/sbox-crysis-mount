using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// What the installed game's files say about one vehicle on wheels or tracks: which model it is, which of the model's
/// parts are its wheels and its tracks, where its driver sits and looks from, which guns turn on it, and how fast it goes.
/// Only what the mount's own driving needs is read; how the vehicle then behaves is the mount's own doing.
/// </summary>
public sealed partial class VehicleDefinition
{
	public const string Folder = "scripts/entities/vehicles/implementations/xml";

	public string Name;
	public string File;
	public string ModelFile;

	/// <summary>The material file this vehicle wears where the model serves several, each in its own paint; null for the model's own.</summary>
	public string Material;

	/// <summary>A needle on the dashboard: a small part of the model that turns about its own middle.</summary>
	public sealed class Dial
	{
		public string Part;
		/// <summary>In the vehicle's own space, in scene units and scene directions.</summary>
		public Vector3 Pivot, Axis;
		/// <summary>How far it turns from rest to its most, in degrees.</summary>
		public float Sweep;
		/// <summary>Whether it shows how hard the engine works rather than how fast the vehicle goes.</summary>
		public bool Engine;
	}

	public List<Dial> Dials = new();

	/// <summary>A place to sit. One of them drives; one may work a gun on a mount that turns.</summary>
	public sealed class Seat
	{
		public string Name;
		public bool Driver;
		/// <summary>In the vehicle's own space, in scene units.</summary>
		public Vector3 At;
		public Vector3? ExitAt;
		/// <summary>The parts of the model this seat's occupant turns: the mount, which swings round, and the gun on it, which tips up and down.</summary>
		public string TurnPart, TipPart;
		public Vector3 TurnPivot, TipPivot;
		/// <summary>
		/// Every part that swings with the mount, and every part that tips with the gun: the named ones and all the
		/// model hangs beneath them, such as a radar on a turret or the barrels on a cannon.
		/// </summary>
		public List<string> TurnParts = new(), TipParts = new();
		/// <summary>The file that describes the gun, where the installed game has one the mount can read.</summary>
		public string GunFile;
		/// <summary>The gun's own model, where the game puts one on the part that tips, and how it sits there, in the vehicle's own space.</summary>
		public string GunModel;
		public Vector3 GunAt;
		public Rotation GunTurn = Rotation.Identity;
		/// <summary>Where the game puts the eye of whoever sits here, and the part it is carried on, where it says.</summary>
		/// <summary>How far the seat's own view keeps level with the horizon (the game's relativeToHorizon): 0 tips and rolls with the vehicle, 1 stays level.</summary>
		public float Level;
		public Vector3? EyeAt;
		public string EyePart;
		/// <summary>The game's camera behind for the seat: where it is held from the point it looks at, and that point, both in the vehicle's own terms.</summary>
		public Vector3? BehindAt, BehindAim;
		/// <summary>A gun fixed to the vehicle that the one in this seat fires along its nose, as a helicopter's pilot does.</summary>
		public string FixedGunFile;
		/// <summary>A second fixed weapon, as an aircraft's rockets, fired with the other trigger.</summary>
		public string MissileFile;
		/// <summary>Whether whoever sits here is shut inside, out of sight.</summary>
		public bool Hidden;
		/// <summary>The vehicle's animations its weapons play as they fire, in turn: a barrel recoiling, a gun spinning.</summary>
		public List<string> FireMotions = new();
		/// <summary>
		/// How far the gun tips, in this engine's degrees (down is positive): from as far up as <see cref="TipUp"/> to as far
		/// down as <see cref="TipDown"/>; how far the mount swings either side of the nose, where it is held (null: all the
		/// way round); and how fast each turns, in degrees a second. As the seat's RotateTurret says.
		/// </summary>
		public float TipUp = -55f, TipDown = 25f;
		public (float Left, float Right)? SwingLimits;
		public float TipSpeed = 90f, SwingSpeed = 90f;
		public bool Gunner => TurnPart is not null && TipPart is not null;
	}

	public List<Seat> Seats = new();

	/// <summary>How sturdy the installed game says the hull is, in its own measure.</summary>
	public float Strength = 200f;

	/// <summary>The same for the engine, a tyre and the fuel tank.</summary>
	public float EngineStrength = 150f, TyreStrength = 100f, TankStrength = 60f;

	/// <summary>Where the engine and the fuel tank are, in the vehicle's own space, in scene units; null where the game gives them no place.</summary>
	public BBox? EngineBox, TankBox;

	/// <summary>The effect the installed game names for a burning fuel tank.</summary>
	public string TankFire;

	/// <summary>The effects the installed game names for an engine that is hurt and badly hurt, and for the vehicle blowing up.</summary>
	public string LightSmoke, HeavySmoke, BlastEffect;

	/// <summary>Where the smoke comes out and where the blast is, in the vehicle's own space, in scene units.</summary>
	public Vector3 SmokeAt = new( 60f, 0f, 40f ), BlastAt = new( 0f, 0f, 40f );

	/// <summary>The model of the vehicle destroyed, where the installed game has one.</summary>
	public string WreckFile;

	/// <summary>How it moves: on the ground, through the air, or on water.</summary>
	public enum Movement { Ground, Air, Water }
	public Movement Moves = Movement.Ground;

	/// <summary>
	/// Through the air: how fast forward, sideways and up it goes, in scene units a second, how fast it turns, in degrees
	/// a second, and how high it may climb above where it took off, in scene units. Whether it lifts off like a
	/// helicopter or tilts its engines like a VTOL makes no odds to the mount.
	/// </summary>
	public float FlyForward = 30f * GameMount.Scale, FlySideways = 15f * GameMount.Scale, FlyUp = 12f * GameMount.Scale, FlyTurn = 60f, FlyCeiling = 500f * GameMount.Scale;

	/// <summary>On water: how fast it turns at most, in degrees a second.</summary>
	public float SailTurn = 50f;

	/// <summary>
	/// One of the vehicle's animations as its description names it (a rotor turning, a door closing, a barrel
	/// recoiling), with the ways it can play, each read from the model's own animation file.
	/// </summary>
	public sealed class Motion
	{
		public string Name;
		public List<MotionState> States = new();
	}

	public sealed class MotionState
	{
		public string Name;
		public Formats.AnmFile Clip;
		/// <summary>Whether it plays round and round, and how fast it may play: the game sets the speed between the two ends.</summary>
		public bool Looped, LoopedWhileHeld;
		public float Speed = 1f, SpeedMin = 1f, SpeedMax = 1f;
		/// <summary>Materials of the moving parts that fade with the speed: a rotor's blades out, its blur in.</summary>
		public List<(string Material, bool Inverted)> Fades = new();
	}
	public List<Motion> Motions = new();

	/// <summary>A node of the model: what it hangs from, where it sits in scene units, and how it is turned in the game's axes.</summary>
	public sealed class Joint
	{
		public string Name, Parent;
		public Vector3 Pivot;
		public System.Numerics.Quaternion Turn = System.Numerics.Quaternion.Identity;
		/// <summary>How it is turned in the terms of what it hangs from: where the animations count their turns from.</summary>
		public System.Numerics.Quaternion Local = System.Numerics.Quaternion.Identity;
		public bool Mesh;
	}
	public Dictionary<string, Joint> Joints = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The model's parts some animation moves, itself or through what it hangs from, that are not wheels or guns: each is drawn on its own.</summary>
	public List<string> AnimatedParts = new();

	/// <summary>How many rounds of each kind the vehicle carries, as the game says; a kind not named is not counted.</summary>
	public Dictionary<string, int> AmmoCapacity = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Whether it runs on tracks, and turns by driving them apart rather than by steering.</summary>
	public bool Tracked;

	/// <summary>The models of its tracks, which the game keeps apart from the vehicle's own.</summary>
	public List<string> TreadFiles = new();

	/// <summary>The model's parts that are wheels, by the names the model gives them.</summary>
	public List<string> WheelParts = new();

	/// <summary>Parts the model carries but a vehicle fresh from the works does not show.</summary>
	public HashSet<string> HiddenParts = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>How far a wheel can move up and down from where it rests, in scene units.</summary>
	public float Travel = 0.25f * GameMount.Scale;

	/// <summary>In the vehicle's own space, in scene units.</summary>
	public Vector3? SeatAt, EyeAt, ExitAt;

	/// <summary>In scene units a second.</summary>
	public float TopSpeed = 20f * GameMount.Scale;
	public float ReverseSpeed = 8f * GameMount.Scale;
	public float Pull = 10f * GameMount.Scale;

	static readonly ConcurrentDictionary<string, VehicleDefinition> _read = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The description in this file if it is of a wheeled vehicle whose model the installed game has; otherwise null.</summary>
	public static VehicleDefinition Read( GameMount mount, string file )
	{
		if ( mount is null || string.IsNullOrEmpty( file ) ) return null;
		return _read.GetOrAdd( file, name =>
		{
			try
			{
				return Parse( mount, name );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't read vehicle {name}: {e.Message}" );
				return null;
			}
		} );
	}

	static VehicleDefinition Parse( GameMount mount, string file )
	{
		var data = mount.ReadFile( file );
		if ( data is null ) return null;

		var root = XmlNode.Parse( data );
		if ( root is null ) return null;

		// Only what rolls on wheels or tracks; boats and aircraft move in ways this driving does not cover.
		var moves = root.Descendants( "MovementParams" ).FirstOrDefault();
		bool wheeled = moves is not null && moves.Children.Any( x => x.Name.Contains( "Wheeled", StringComparison.OrdinalIgnoreCase ) );
		bool tracked = moves is not null && moves.Children.Any( x => x.Name.Equals( "Tank", StringComparison.OrdinalIgnoreCase ) );
		var flies = moves?.Children.FirstOrDefault( x => x.Name is "Helicopter" or "VTOL" );
		var sails = moves?.Children.FirstOrDefault( x => x.Name.Contains( "Boat", StringComparison.OrdinalIgnoreCase ) );
		if ( !wheeled && !tracked && flies is null && sails is null ) return null;

		string model = root.Descendants( "Animated" ).Select( x => x.Get( "filename" ) ).FirstOrDefault( x => !string.IsNullOrEmpty( x ) );
		if ( model is null || !mount.FileExists( model ) ) return null;

		string plain = System.IO.Path.GetFileNameWithoutExtension( file );
		var found = new VehicleDefinition { Name = root.Get( "name", plain ), File = file, ModelFile = PakFile.Normalize( model ), Tracked = tracked };

		if ( flies is not null )
		{
			found.Moves = Movement.Air;
			found.FlyForward = Math.Clamp( flies.GetFloat( "maxFwdSpeed", 30f ), 10f, 90f ) * GameMount.Scale;
			found.FlySideways = Math.Clamp( flies.GetFloat( "maxLeftSpeed", 15f ), 5f, 50f ) * GameMount.Scale;
			found.FlyUp = Math.Clamp( flies.GetFloat( "maxUpSpeed", 12f ), 4f, 25f ) * GameMount.Scale;
			found.FlyCeiling = Math.Clamp( flies.GetFloat( "altitudeMax", 500f ), 50f, 1500f ) * GameMount.Scale;
			// The helicopter gives its turn in radians a second, the VTOL in degrees.
			float turnRate = flies.GetFloat( "maxYawRate", 1f );
			found.FlyTurn = Math.Clamp( turnRate < 6.3f ? turnRate * 180f / MathF.PI : turnRate * 3f, 30f, 120f );
			found.TopSpeed = found.FlyForward;
		}
		else if ( sails is not null )
		{
			found.Moves = Movement.Water;
			found.TopSpeed = Math.Clamp( sails.GetFloat( "velMax", 15f ), 5f, 40f ) * GameMount.Scale;
			found.ReverseSpeed = Math.Clamp( sails.GetFloat( "velMaxReverse", 6f ), 2f, 20f ) * GameMount.Scale;
			found.Pull = Math.Clamp( sails.GetFloat( "acceleration", 5f ), 2f, 20f ) * GameMount.Scale;
			found.SailTurn = Math.Clamp( sails.GetFloat( "turnRateMax", 0.9f ) * 180f / MathF.PI, 20f, 120f );
		}

		// A track is a model of its own that the game lays along the vehicle's side.
		foreach ( var tread in root.Descendants( "Tread" ) )
		{
			string shape = tread.Get( "filename" );
			if ( string.IsNullOrEmpty( shape ) ) continue;
			shape = PakFile.Normalize( shape );
			if ( mount.FileExists( shape ) && !found.TreadFiles.Contains( shape ) ) found.TreadFiles.Add( shape );
		}

		// Some run on tracks though their file drives them as on wheels, as the anti-air tank: what has tracks is tracked.
		if ( found.TreadFiles.Count > 0 ) found.Tracked = true;

		float travel = 0f;
		foreach ( var part in root.Descendants( "Part" ) )
		{
			string name = part.Get( "name" );
			if ( string.IsNullOrEmpty( name ) ) continue;

			if ( part.Get( "isHidden", "0" ) == "1" ) found.HiddenParts.Add( name );

			// A wheel says so directly beneath its own part; the body holds every wheel further down and is not one.
			var wheel = part.Child( "SubPartWheel" ) ?? part.Children.Select( x => x.Child( "SubPartWheel" ) ).FirstOrDefault( x => x is not null );
			if ( wheel is null || part.Descendants( "Part" ).Any() ) continue;

			if ( !found.WheelParts.Contains( name, StringComparer.OrdinalIgnoreCase ) ) found.WheelParts.Add( name );
			travel = MathF.Max( travel, wheel.GetFloat( "suspLength", 0.25f ) );
		}

		if ( found.WheelParts.Count < 3 && found.Moves == Movement.Ground ) return null;
		foreach ( var wheel in found.WheelParts ) found.HiddenParts.Remove( wheel );
		if ( travel > 0.05f ) found.Travel = Math.Clamp( travel, 0.12f, 0.5f ) * GameMount.Scale;

		// Where one model serves several vehicles, each names its paints; the one called as this vehicle is, is its own.
		foreach ( var paint in root.Descendants( "Paint" ) )
		{
			string worn = paint.Get( "material" );
			if ( string.IsNullOrEmpty( worn ) ) continue;
			if ( !System.IO.Path.GetFileNameWithoutExtension( worn ).Equals( plain, StringComparison.OrdinalIgnoreCase ) ) continue;
			worn = PakFile.Normalize( worn );
			if ( worn.EndsWith( ".mtl" ) ) worn = worn[..^4];
			if ( mount.FileExists( worn + ".mtl" ) ) found.Material = worn;
		}

		// Named places, from the description first and from the model where the description leaves them out.
		var places = new Dictionary<string, Vector3>( StringComparer.OrdinalIgnoreCase );
		var pivots = new Dictionary<string, Vector3>( StringComparer.OrdinalIgnoreCase );
		var frames = new Dictionary<string, System.Numerics.Matrix4x4>( StringComparer.OrdinalIgnoreCase );
		var parents = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var meshes = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		try
		{
			var shape = new CgfFile( mount.ReadFile( model ) );
			foreach ( var helper in shape.Helpers )
			{
				if ( string.IsNullOrEmpty( helper.Name ) ) continue;
				places[helper.Name] = GameMount.ToScene( helper.Position );

				// A point a part turns about can be a helper of its own, as the pivot of a VTOL's gun.
				if ( !pivots.ContainsKey( helper.Name ) ) { pivots[helper.Name] = places[helper.Name]; frames[helper.Name] = helper.Transform; }

				// A part can hang from a helper, as a tank's barrel hangs from the point it recoils along.
				if ( !string.IsNullOrEmpty( helper.ParentName ) ) parents[helper.Name] = helper.ParentName;
			}
			foreach ( var piece in shape.Parts )
			{
				if ( string.IsNullOrEmpty( piece.NodeName ) ) continue;
				pivots[piece.NodeName] = GameMount.ToScene( piece.World.Translation );
				frames[piece.NodeName] = piece.World;
				if ( !string.IsNullOrEmpty( piece.ParentName ) ) parents[piece.NodeName] = piece.ParentName;
				meshes.Add( piece.NodeName );
			}

			// The needles: flat slips of the model. Each turns in its own plane, about where its node sits.
			foreach ( var part in root.Descendants( "Part" ) )
			{
				var turns = part.Descendants( "Dials" ).FirstOrDefault();
				string name = part.Get( "name" );
				if ( turns is null || string.IsNullOrEmpty( name ) || part.Descendants( "Part" ).Any() ) continue;

				var slip = shape.Parts.FirstOrDefault( x => name.Equals( x.NodeName, StringComparison.OrdinalIgnoreCase ) );
				if ( slip is null || slip.Positions.Length < 3 || slip.Indices.Length < 3 ) continue;

				var a = GameMount.ToScene( slip.Positions[slip.Indices[0]] );
				var b = GameMount.ToScene( slip.Positions[slip.Indices[1]] );
				var c = GameMount.ToScene( slip.Positions[slip.Indices[2]] );
				var flat = Vector3.Cross( b - a, c - a );
				if ( flat.Length < 0.0001f ) continue;

				found.Dials.Add( new Dial
				{
					Part = slip.NodeName,
					Pivot = GameMount.ToScene( slip.World.Translation ),
					Axis = flat.Normal,
					Sweep = Math.Clamp( turns.GetFloat( "rotationMax", 180f ), 20f, 340f ),
					Engine = name.Contains( "rev", StringComparison.OrdinalIgnoreCase ),
				} );
			}
		}
		catch ( Exception )
		{
		}

		// The vehicle file nests its parts as the model does; where the model's own tree says nothing, that nesting tells what hangs from what.
		foreach ( var part in root.Descendants( "Part" ) )
		{
			if ( part.Get( "name" ) is not { Length: > 0 } holderName ) continue;
			foreach ( var inner in part.ChildrenNamed( "Parts" ).SelectMany( x => x.ChildrenNamed( "Part" ) ) )
				if ( inner.Get( "name" ) is { Length: > 0 } child && !parents.ContainsKey( child ) ) parents[child] = holderName;
		}

		foreach ( var helper in root.Descendants( "Helper" ) )
		{
			if ( helper.Get( "name" ) is not { Length: > 0 } name || Place( helper.Get( "position" ) ) is not { } at ) continue;
			places[name] = at;
			if ( helper.Get( "part" ) is { Length: > 0 } on ) parents[name] = on;
		}

		foreach ( var ammo in root.Descendants( "AmmoTypes" ).SelectMany( x => x.ChildrenNamed( "Ammo" ) ) )
			if ( ammo.Get( "type" ) is { Length: > 0 } kind ) found.AmmoCapacity[kind] = ammo.GetInt( "capacity", 0 );

		// Every seat that has a place in the model; the driver's first.
		foreach ( var each in root.Descendants( "Seat" ) )
		{
			string sitName = each.Get( "sitHelper" );
			if ( each.Get( "name" ) is not { Length: > 0 } seatName || sitName is null || !places.TryGetValue( sitName, out var where ) ) continue;
			// A tank's driver sits shut inside, where the game puts them at the gunner's hatch; both seats are kept.
			bool shut = each.Get( "isPassengerHidden", "0" ) == "1";
			if ( found.Seats.Any( x => ( x.At - where ).Length < 6f && !x.Hidden && !shut ) ) continue;

			var made = new Seat { Name = seatName, Driver = each.Get( "isDriver", "0" ) == "1", At = where, Hidden = shut };
			if ( each.Get( "enterHelper" ) is { } way && places.TryGetValue( way, out var wayAt ) ) made.ExitAt = wayAt;

			// The first person view the game gives the seat: the place the eye is at, and what carries it.
			var look = each.Descendants( "View" ).FirstOrDefault( x => x.Get( "class", "" ).Equals( "FirstPerson", StringComparison.OrdinalIgnoreCase ) )?.Child( "FirstPerson" );
			if ( look?.Get( "helper" ) is { Length: > 0 } eyeName && places.TryGetValue( eyeName, out var seenAt ) )
			{
				made.EyeAt = seenAt + ( Place( look.Get( "offset" ) ) ?? Vector3.Zero );
				made.EyePart = parents.GetValueOrDefault( eyeName );
				// How far the view keeps level with the horizon rather than tipping with the vehicle: 0 tips fully.
				made.Level = Math.Clamp( look.GetFloat( "relativeToHorizon", 0f ), 0f, 1f );
			}

			var behind = each.Descendants( "ActionThirdPerson" ).FirstOrDefault();
			if ( behind is not null )
			{
				made.BehindAt = Place( behind.Get( "cameraPosOffset" ) );
				made.BehindAim = Place( behind.Get( "cameraAimOffset" ) );
			}

			// A seat at a gun names the part that swings round and the part that tips. In a tank the driver works
			// the main gun too.
			var turns = each.Descendants( "RotateTurret" ).FirstOrDefault();
			string swing = turns?.Child( "Yaw" )?.Get( "part" ), tip = turns?.Child( "Pitch" )?.Get( "part" );

			// A gun seat that names no parts to turn turns the part its gun is on, and what that hangs from: the VTOL's.
			bool turnsAtAll = turns is not null || each.Descendants( "SeatAction" ).Any( x => x.Get( "class", "" ).Equals( "RotateTurret", StringComparison.OrdinalIgnoreCase ) );
			if ( turnsAtAll && swing is null && tip is null
				&& each.Descendants( "Weapon" ).Select( x => x.Get( "part" ) ).FirstOrDefault( x => !string.IsNullOrEmpty( x ) ) is { } carried
				&& parents.GetValueOrDefault( carried ) is { } holder )
			{
				tip = carried;
				swing = holder;
			}
			if ( swing is not null && tip is not null && pivots.TryGetValue( swing, out var swingAt ) && pivots.TryGetValue( tip, out var tipAt )
				&& !found.HiddenParts.Contains( swing ) && !found.HiddenParts.Contains( tip ) )
			{
				made.TurnPart = pivots.Keys.First( x => x.Equals( swing, StringComparison.OrdinalIgnoreCase ) );
				made.TipPart = pivots.Keys.First( x => x.Equals( tip, StringComparison.OrdinalIgnoreCase ) );
				made.TurnPivot = swingAt;
				made.TipPivot = tipAt;

				// What hangs beneath a part in the model goes where the part goes.
				bool Under( string part, string top )
				{
					for ( string at = part; at is not null; at = parents.GetValueOrDefault( at ) )
						if ( at.Equals( top, StringComparison.OrdinalIgnoreCase ) ) return true;
					return false;
				}
				foreach ( var part in pivots.Keys )
				{
					if ( !meshes.Contains( part ) ) continue;
					if ( found.HiddenParts.Contains( part ) || found.WheelParts.Contains( part, StringComparer.OrdinalIgnoreCase ) ) continue;
					if ( Under( part, made.TipPart ) ) made.TipParts.Add( part );
					else if ( Under( part, made.TurnPart ) ) made.TurnParts.Add( part );
				}

				// How far and how fast: the game's pitch is up-positive, this engine's down-positive.
				float[] Limits( XmlNode axis ) => axis?.Child( "Limits" )?.ChildrenNamed( "Limit" ).Select( x => x.GetFloat( "value", 0f ) ).ToArray() ?? Array.Empty<float>();
				var pitch = turns?.Child( "Pitch" );
				var yaw = turns?.Child( "Yaw" );
				var tipping = Limits( pitch );
				if ( tipping.Length >= 2 ) { made.TipUp = -MathF.Max( tipping[0], tipping[1] ); made.TipDown = -MathF.Min( tipping[0], tipping[1] ); }
				var swinging = Limits( yaw );
				if ( swinging.Length >= 2 && ( swinging[0] != 0f || swinging[1] != 0f ) ) made.SwingLimits = (MathF.Min( swinging[0], swinging[1] ), MathF.Max( swinging[0], swinging[1] ));
				if ( pitch?.GetFloat( "speed", 0f ) is > 0f and var tipSpeed ) made.TipSpeed = tipSpeed;
				if ( yaw?.GetFloat( "speed", 0f ) is > 0f and var swingSpeed ) made.SwingSpeed = swingSpeed;

				string gun = each.Descendants( "Weapon" ).Select( x => x.Get( "class" ) ).FirstOrDefault( x => !string.IsNullOrEmpty( x ) );
				made.GunFile = FindGun( mount, gun );
				FindGunModel( mount, made, frames.GetValueOrDefault( made.TipPart, System.Numerics.Matrix4x4.Identity ) );
			}

			// A seat with guns but no turret fires them along the vehicle's nose: a helicopter's or a VTOL's pilot.
			if ( !made.Gunner && !turnsAtAll && found.Moves == Movement.Air )
			{
				var fixedGuns = each.Descendants( "Weapon" ).Select( x => x.Get( "class" ) ).Where( x => !string.IsNullOrEmpty( x ) ).Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
				made.FixedGunFile = FindGun( mount, fixedGuns.FirstOrDefault() );
				if ( fixedGuns.Count > 1 ) made.MissileFile = FindGun( mount, fixedGuns[1] );
			}

			made.FireMotions = each.Descendants( "Weapon" ).SelectMany( x => x.Descendants( "Animation" ) ).Select( x => x.Get( "name" ) )
				.Where( x => !string.IsNullOrEmpty( x ) ).Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
			found.Seats.Add( made );
		}

		found.Seats = found.Seats.OrderByDescending( x => x.Driver ).ToList();

		var seat = root.Descendants( "Seat" ).FirstOrDefault( x => x.Get( "isDriver", "0" ) == "1" ) ?? root.Descendants( "Seat" ).FirstOrDefault( x => x.Get( "sitHelper" ) is not null );
		if ( seat is not null )
		{
			if ( seat.Get( "sitHelper" ) is { } sit && places.TryGetValue( sit, out var sitAt ) ) found.SeatAt = sitAt;
			if ( seat.Get( "enterHelper" ) is { } enter && places.TryGetValue( enter, out var enterAt ) ) found.ExitAt = enterAt;
		}

		if ( places.TryGetValue( "driverEyePos", out var eyeAt ) ) found.EyeAt = eyeAt;

		// How sturdy it is, what it shows as it weakens, and what is left of it.
		var hull = root.Descendants( "Component" ).FirstOrDefault( x => x.Get( "name", "" ).Equals( "Hull", StringComparison.OrdinalIgnoreCase ) );
		if ( hull is not null ) found.Strength = Math.Clamp( hull.GetFloat( "damageMax", 200f ), 50f, 2000f );

		// The parts that can be hurt apart from the hull, each with its own sturdiness and, where given, its own place.
		foreach ( var piece in root.Descendants( "Component" ) )
		{
			string called = piece.Get( "name", "" );
			float sturdy = piece.GetFloat( "damageMax", 0f );
			if ( sturdy <= 0f ) continue;

			BBox? where = null;
			if ( Place( piece.Get( "minBound" ) ) is { } low && Place( piece.Get( "maxBound" ) ) is { } high && ( high - low ).Length > 4f )
				where = new BBox( Vector3.Min( low, high ), Vector3.Max( low, high ) );

			if ( called.Equals( "Engine", StringComparison.OrdinalIgnoreCase ) ) { found.EngineStrength = sturdy; found.EngineBox = where; }
			else if ( called.Contains( "Fuel", StringComparison.OrdinalIgnoreCase ) && found.TankBox is null ) { found.TankStrength = sturdy; found.TankBox = where; }
			else if ( called.StartsWith( "wheel", StringComparison.OrdinalIgnoreCase ) ) found.TyreStrength = sturdy;
		}

		string hullLight = null, hullHeavy = null;
		Vector3? hullAt = null;
		foreach ( var shown in root.Descendants( "DamageEffect" ) )
		{
			string kind = shown.Get( "name", "" ), effect = shown.Get( "effect" );
			if ( string.IsNullOrEmpty( effect ) || mount.FindEffect( effect ) is null ) continue;
			places.TryGetValue( shown.Get( "helper", "" ), out var where );
			bool placed = places.ContainsKey( shown.Get( "helper", "" ) );

			// Aircraft name theirs for what they are ("HeliEngineDamaged25"); a VTOL has only its hull's.
			if ( kind.EndsWith( "EngineDamaged25", StringComparison.OrdinalIgnoreCase ) ) { found.LightSmoke = effect; if ( placed ) found.SmokeAt = where; }
			else if ( kind.EndsWith( "EngineDamaged75", StringComparison.OrdinalIgnoreCase ) ) found.HeavySmoke = effect;
			else if ( kind.EndsWith( "HullDamaged25", StringComparison.OrdinalIgnoreCase ) ) { hullLight ??= effect; if ( placed ) hullAt ??= where; }
			else if ( kind.EndsWith( "HullDamaged75", StringComparison.OrdinalIgnoreCase ) ) hullHeavy ??= effect;
			else if ( kind.Contains( "Fuel", StringComparison.OrdinalIgnoreCase ) && kind.Contains( "Burning", StringComparison.OrdinalIgnoreCase ) ) found.TankFire ??= effect;
			else if ( kind.Equals( "VehicleDestroyed", StringComparison.OrdinalIgnoreCase ) ) { found.BlastEffect ??= effect; if ( placed ) found.BlastAt = where; }
		}

		if ( found.LightSmoke is null && hullLight is not null )
		{
			found.LightSmoke = hullLight;
			found.HeavySmoke ??= hullHeavy;
			if ( hullAt is { } smokeAt ) found.SmokeAt = smokeAt;
		}

		ReadLamps( mount, root, found, places, parents, frames );

		string wreck = root.Descendants( "Animated" ).Select( x => x.Get( "filenameDestroyed" ) ).FirstOrDefault( x => !string.IsNullOrEmpty( x ) );
		if ( wreck is not null && mount.FileExists( wreck ) ) found.WreckFile = PakFile.Normalize( wreck );

		var power = root.Descendants( "Power" ).FirstOrDefault();
		if ( power is not null )
		{
			found.TopSpeed = Math.Clamp( power.GetFloat( "topSpeed", 20f ), 8f, 45f ) * GameMount.Scale;
			found.ReverseSpeed = Math.Clamp( power.GetFloat( "reverseSpeed", 8f ), 4f, 20f ) * GameMount.Scale;
			found.Pull = Math.Clamp( power.GetFloat( "acceleration", 10f ), 5f, 20f ) * GameMount.Scale;
		}

		ReadMotions( mount, root, found );
		return found;
	}

	/// <summary>
	/// The description of a vehicle's gun among those the installed game keeps for its weapons: the one named as the
	/// vehicle names it, or failing that the hand-held gun whose name is part of that name.
	/// </summary>
	static string FindGun( GameMount mount, string named )
	{
		if ( string.IsNullOrEmpty( named ) ) return null;
		string wanted = named.ToLowerInvariant();
		var all = mount.FilesNamed( "", ".xml" ).Where( x => x.Contains( "scripts/entities/items/xml", StringComparison.OrdinalIgnoreCase ) ).ToList();
		string Stem( string path ) => System.IO.Path.GetFileNameWithoutExtension( path ).ToLowerInvariant();
		return all.FirstOrDefault( x => Stem( x ) == wanted )
			?? all.Where( x => Stem( x ).Length >= 4 && wanted.Contains( Stem( x ) ) ).OrderByDescending( x => Stem( x ).Length ).FirstOrDefault();
	}

	/// <summary>
	/// The model the game sets on the part that tips, where the gun's description has one: the gun as the vehicle carries
	/// it, turned as the description says on that part.
	/// </summary>
	static void FindGunModel( GameMount mount, Seat seat, System.Numerics.Matrix4x4 tip )
	{
		var data = seat.GunFile is null ? null : mount.ReadFile( seat.GunFile );
		var geometry = data is null ? null : XmlNode.Parse( data )?.Child( "geometry" );
		var shown = new[] { geometry?.Child( "thirdperson" ), geometry?.Child( "firstperson" ) }
			.FirstOrDefault( x => x?.Get( "name" ) is { } name && name.EndsWith( ".cgf", StringComparison.OrdinalIgnoreCase ) && mount.FileExists( PakFile.Normalize( name ) ) );
		if ( shown is null ) return;

		var angles = ( shown.Get( "angles" ) ?? "0,0,0" ).Split( ',' ).Select( x => float.TryParse( x, NumberStyles.Float, CultureInfo.InvariantCulture, out float v ) ? v * MathF.PI / 180f : 0f ).ToArray();
		var offset = Place( shown.Get( "position" ) ) ?? Vector3.Zero;
		var turn = angles.Length == 3
			? System.Numerics.Matrix4x4.CreateRotationX( angles[0] ) * System.Numerics.Matrix4x4.CreateRotationY( angles[1] ) * System.Numerics.Matrix4x4.CreateRotationZ( angles[2] )
			: System.Numerics.Matrix4x4.Identity;
		var world = turn * tip;
		if ( !System.Numerics.Matrix4x4.Decompose( world, out _, out var rotation, out var position ) ) return;

		seat.GunModel = PakFile.Normalize( shown.Get( "name" ) );
		seat.GunTurn = GameMount.ToSceneRotation( rotation );
		seat.GunAt = GameMount.ToScene( position ) + seat.GunTurn * offset;
	}

	static Vector3? Place( string text )
	{
		if ( string.IsNullOrEmpty( text ) ) return null;
		var parts = text.Split( ',' );
		if ( parts.Length < 3 ) return null;
		if ( !float.TryParse( parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x ) ) return null;
		if ( !float.TryParse( parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y ) ) return null;
		if ( !float.TryParse( parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z ) ) return null;
		return GameMount.ToScene( new System.Numerics.Vector3( x, y, z ) );
	}
}
