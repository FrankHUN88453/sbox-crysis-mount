using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;

namespace CrysisMount.Vehicles;

public sealed partial class VehicleDefinition
{
	/// <summary>A lamp on the vehicle, as its description and the game's default vehicle lights make it.</summary>
	public sealed class Lamp
	{
		public string Name;
		/// <summary>The part it rides on, so it turns with a turret or a wing.</summary>
		public string Part;
		/// <summary>Where it sits and which way it shines, in the vehicle's own space.</summary>
		public Vector3 At, Toward = Vector3.Forward;
		public Color Color = Color.White;
		/// <summary>How far it reaches, in scene units; how bright; and how wide its cone is, in degrees.</summary>
		public float Reach, Brightness, Cone;
		/// <summary>A lamp that throws light ahead (a head or search light), rather than one only seen glowing.</summary>
		public bool Beam;
	}

	/// <summary>Lamps a seat switches together: by hand ("toggle") or with the brakes ("brake").</summary>
	public sealed class LampGroup
	{
		public string Seat;
		public string Activation;
		public List<string> Lamps = new();
	}

	/// <summary>An exhaust: where the engine's smoke comes out and which way, and the part it rides on.</summary>
	public sealed class Exhaust
	{
		public Vector3 At, Toward = Vector3.Backward;
		public string Part;
	}

	public List<Lamp> Lamps { get; } = new();
	public List<LampGroup> LampGroups { get; } = new();
	public List<Exhaust> Exhausts { get; } = new();

	/// <summary>The effects the installed game names for the engine starting, running and stopping.</summary>
	public string ExhaustStart, ExhaustRunning, ExhaustStop;

	static Dictionary<string, XmlNode> _lampKinds;

	/// <summary>The game's default vehicle lights, by type.</summary>
	static Dictionary<string, XmlNode> LampKinds( GameMount mount )
	{
		if ( _lampKinds is not null ) return _lampKinds;
		var kinds = new Dictionary<string, XmlNode>( StringComparer.OrdinalIgnoreCase );
		try
		{
			var data = mount.ReadFile( "scripts/entities/vehicles/lights/defaultvehiclelights.xml" );
			if ( data is not null )
				foreach ( var light in XmlNode.Parse( data ).Descendants( "Light" ) )
					if ( light.Get( "type" ) is { Length: > 0 } type ) kinds[type] = light;
		}
		catch ( Exception )
		{
		}
		return _lampKinds = kinds;
	}

	/// <summary>The vehicle's lamps, which seat switches them, and its exhausts.</summary>
	static void ReadLamps( GameMount mount, XmlNode root, VehicleDefinition found, Dictionary<string, Vector3> places,
		Dictionary<string, string> parents, Dictionary<string, System.Numerics.Matrix4x4> frames )
	{
		// Which way each named place faces: the description's own direction, else the model's helper's.
		var facing = new Dictionary<string, Vector3>( StringComparer.OrdinalIgnoreCase );
		foreach ( var helper in root.Descendants( "Helper" ) )
			if ( helper.Get( "name" ) is { Length: > 0 } name && Place( helper.Get( "direction" ) ) is { } way && way.Length > 0.0001f )
				facing[name] = way.Normal;

		Vector3 Facing( string name, Vector3 otherwise )
		{
			if ( facing.TryGetValue( name, out var way ) ) return way;
			if ( frames.TryGetValue( name, out var frame ) )
			{
				var forward = GameMount.ToSceneDirection( new System.Numerics.Vector3( frame.M21, frame.M22, frame.M23 ) );
				if ( forward.Length > 0.0001f ) return forward.Normal;
			}
			return otherwise;
		}

		var kinds = LampKinds( mount );
		foreach ( var part in root.Descendants( "Part" ) )
		{
			if ( !part.Get( "class", "" ).Equals( "Light", StringComparison.OrdinalIgnoreCase ) ) continue;
			var light = part.ChildrenNamed( "Light" ).FirstOrDefault();
			string name = part.Get( "name" ), helper = part.Get( "helper" );
			if ( light is null || string.IsNullOrEmpty( name ) || string.IsNullOrEmpty( helper ) || !places.TryGetValue( helper, out var at ) ) continue;

			string type = light.Get( "type", "" );
			kinds.TryGetValue( type, out var kind );
			string Value( string key ) => light.Get( key ) ?? kind?.Get( key );
			float Number( string key, float otherwise ) =>
				float.TryParse( Value( key ), NumberStyles.Float, CultureInfo.InvariantCulture, out float v ) ? v : otherwise;

			var color = Color.White;
			if ( Value( "diffuse" )?.Split( ',' ) is { Length: >= 3 } rgb
				&& float.TryParse( rgb[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r )
				&& float.TryParse( rgb[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float g )
				&& float.TryParse( rgb[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float b ) )
				color = new Color( r, g, b );

			float cone = Number( "frustumAngle", 0f );
			found.Lamps.Add( new Lamp
			{
				Name = name,
				Part = parents.GetValueOrDefault( helper ) ?? parents.GetValueOrDefault( name ),
				At = at,
				Toward = Facing( helper, Vector3.Forward ),
				Color = color,
				Reach = Number( "radius", 0f ) * GameMount.Scale,
				Brightness = Number( "diffuseMult", 1f ),
				Cone = cone,
				// What reaches a few metres throws light; the rest are the small glows of flares and rear lamps.
				Beam = Number( "radius", 0f ) >= 2f,
			} );
		}

		foreach ( var seat in root.Descendants( "Seat" ) )
		{
			string seatName = seat.Get( "name", "" );
			foreach ( var lights in seat.Descendants( "SeatAction" ).Where( x => x.Get( "class", "" ).Equals( "Lights", StringComparison.OrdinalIgnoreCase ) ).SelectMany( x => x.ChildrenNamed( "Lights" ) ) )
			{
				var group = new LampGroup { Seat = seatName, Activation = lights.Get( "activation", "toggle" ) };
				foreach ( var lamp in lights.Descendants( "LightPart" ) )
					if ( lamp.Get( "value" ) is { Length: > 0 } named && found.Lamps.Any( x => x.Name.Equals( named, StringComparison.OrdinalIgnoreCase ) ) )
						group.Lamps.Add( named );
				if ( group.Lamps.Count > 0 ) found.LampGroups.Add( group );
			}
		}

		var exhaust = root.Descendants( "Exhaust" ).FirstOrDefault();
		if ( exhaust is not null && exhaust.Get( "outsideWater", "1" ) != "0" )
		{
			string Effect( string tag ) => exhaust.ChildrenNamed( tag ).FirstOrDefault()?.Get( "effect" ) is { Length: > 0 } e && mount.FindEffect( e ) is not null ? e : null;
			found.ExhaustStart = Effect( "EngineStart" );
			found.ExhaustRunning = Effect( "EngineRunning" );
			found.ExhaustStop = Effect( "EngineStop" );
			foreach ( var helper in exhaust.Descendants( "Helper" ) )
			{
				if ( helper.Get( "value" ) is not { Length: > 0 } named || !places.TryGetValue( named, out var at ) ) continue;
				found.Exhausts.Add( new Exhaust { At = at, Toward = Facing( named, Vector3.Backward ), Part = parents.GetValueOrDefault( named ) } );
			}
		}
	}
}
