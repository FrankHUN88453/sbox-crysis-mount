using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// What the installed game's files say about one wheeled vehicle: which model it is, which of the model's parts
/// are its wheels, where its driver sits and looks from, and how fast it goes. Only what the mount's own
/// driving needs is read; how the vehicle then behaves is the mount's own doing.
/// </summary>
public sealed class VehicleDefinition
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
		/// <summary>The file that describes the gun, where the installed game has one the mount can read.</summary>
		public string GunFile;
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

		// Only what rolls on wheels; boats, aircraft and tracked vehicles move in ways this driving does not cover.
		var moves = root.Descendants( "MovementParams" ).FirstOrDefault();
		bool wheeled = moves is not null && moves.Children.Any( x => x.Name.Contains( "Wheeled", StringComparison.OrdinalIgnoreCase ) );
		if ( !wheeled ) return null;

		string model = root.Descendants( "Animated" ).Select( x => x.Get( "filename" ) ).FirstOrDefault( x => !string.IsNullOrEmpty( x ) );
		if ( model is null || !mount.FileExists( model ) ) return null;

		string plain = System.IO.Path.GetFileNameWithoutExtension( file );
		var found = new VehicleDefinition { Name = root.Get( "name", plain ), File = file, ModelFile = PakFile.Normalize( model ) };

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

		if ( found.WheelParts.Count < 3 ) return null;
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
		try
		{
			var shape = new CgfFile( mount.ReadFile( model ) );
			foreach ( var helper in shape.Helpers )
				if ( !string.IsNullOrEmpty( helper.Name ) ) places[helper.Name] = GameMount.ToScene( helper.Position );
			foreach ( var piece in shape.Parts )
				if ( !string.IsNullOrEmpty( piece.NodeName ) ) pivots[piece.NodeName] = GameMount.ToScene( piece.World.Translation );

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

		foreach ( var helper in root.Descendants( "Helper" ) )
		{
			if ( helper.Get( "name" ) is { Length: > 0 } name && Place( helper.Get( "position" ) ) is { } at ) places[name] = at;
		}

		// Every seat that has a place in the model; the driver's first.
		foreach ( var each in root.Descendants( "Seat" ) )
		{
			string sitName = each.Get( "sitHelper" );
			if ( each.Get( "name" ) is not { Length: > 0 } seatName || sitName is null || !places.TryGetValue( sitName, out var where ) ) continue;
			if ( found.Seats.Any( x => ( x.At - where ).Length < 6f ) ) continue;

			var made = new Seat { Name = seatName, Driver = each.Get( "isDriver", "0" ) == "1", At = where };
			if ( each.Get( "enterHelper" ) is { } way && places.TryGetValue( way, out var wayAt ) ) made.ExitAt = wayAt;

			// A seat at a gun names the part that swings round and the part that tips; a driver who is also the
			// gunner is left to drive.
			var turns = each.Descendants( "RotateTurret" ).FirstOrDefault();
			string swing = turns?.Child( "Yaw" )?.Get( "part" ), tip = turns?.Child( "Pitch" )?.Get( "part" );
			if ( !made.Driver && swing is not null && tip is not null && pivots.TryGetValue( swing, out var swingAt ) && pivots.TryGetValue( tip, out var tipAt )
				&& !found.HiddenParts.Contains( swing ) && !found.HiddenParts.Contains( tip ) )
			{
				made.TurnPart = pivots.Keys.First( x => x.Equals( swing, StringComparison.OrdinalIgnoreCase ) );
				made.TipPart = pivots.Keys.First( x => x.Equals( tip, StringComparison.OrdinalIgnoreCase ) );
				made.TurnPivot = swingAt;
				made.TipPivot = tipAt;

				string gun = each.Descendants( "Weapon" ).Select( x => x.Get( "class" ) ).FirstOrDefault( x => !string.IsNullOrEmpty( x ) );
				made.GunFile = FindGun( mount, gun );
			}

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

		foreach ( var shown in root.Descendants( "DamageEffect" ) )
		{
			string kind = shown.Get( "name", "" ), effect = shown.Get( "effect" );
			if ( string.IsNullOrEmpty( effect ) || mount.FindEffect( effect ) is null ) continue;
			places.TryGetValue( shown.Get( "helper", "" ), out var where );
			bool placed = places.ContainsKey( shown.Get( "helper", "" ) );

			if ( kind.Equals( "EngineDamaged25", StringComparison.OrdinalIgnoreCase ) ) { found.LightSmoke ??= effect; if ( placed ) found.SmokeAt = where; }
			else if ( kind.Equals( "EngineDamaged75", StringComparison.OrdinalIgnoreCase ) ) found.HeavySmoke ??= effect;
			else if ( kind.Contains( "Fuel", StringComparison.OrdinalIgnoreCase ) && kind.Contains( "Burning", StringComparison.OrdinalIgnoreCase ) ) found.TankFire ??= effect;
			else if ( kind.Equals( "VehicleDestroyed", StringComparison.OrdinalIgnoreCase ) ) { found.BlastEffect ??= effect; if ( placed ) found.BlastAt = where; }
		}

		string wreck = root.Descendants( "Animated" ).Select( x => x.Get( "filenameDestroyed" ) ).FirstOrDefault( x => !string.IsNullOrEmpty( x ) );
		if ( wreck is not null && mount.FileExists( wreck ) ) found.WreckFile = PakFile.Normalize( wreck );

		var power = root.Descendants( "Power" ).FirstOrDefault();
		if ( power is not null )
		{
			found.TopSpeed = Math.Clamp( power.GetFloat( "topSpeed", 20f ), 8f, 45f ) * GameMount.Scale;
			found.ReverseSpeed = Math.Clamp( power.GetFloat( "reverseSpeed", 8f ), 4f, 20f ) * GameMount.Scale;
			found.Pull = Math.Clamp( power.GetFloat( "acceleration", 10f ), 5f, 20f ) * GameMount.Scale;
		}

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
