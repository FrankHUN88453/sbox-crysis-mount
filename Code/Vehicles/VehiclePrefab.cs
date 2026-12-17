using System;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount.Vehicles;

/// <summary>
/// A vehicle of the installed game as something to ask for, on wheels or tracks, in the air or on the water: its model on the mount's own driving.
/// </summary>
public sealed class VehiclePrefab : ResourceLoader<GameMount>
{
	readonly string _file;

	VehiclePrefab( string file ) => _file = file;

	/// <summary>One for each vehicle the installed game describes and has the model of, that the mount can drive, fly or sail.</summary>
	public static int AddAll( GameMount mount, MountContext context )
	{
		int count = 0;
		foreach ( var file in mount.FilesIn( VehicleDefinition.Folder, ".xml" ).OrderBy( x => x, StringComparer.OrdinalIgnoreCase ) )
		{
			var definition = VehicleDefinition.Read( mount, file );
			if ( definition is null ) continue;

			var loader = new VehiclePrefab( file );
			loader.Tags.Add( "item" );
			loader.Tags.Add( "vehicle" );
			context.Add( ResourceType.PrefabFile, $"vehicles/{System.IO.Path.GetFileNameWithoutExtension( file ).ToLowerInvariant()}.prefab", loader );
			count++;
		}

		return count;
	}

	protected override object Load()
	{
		var definition = VehicleDefinition.Read( Host, _file );
		if ( definition is null ) return null;

		string title = string.Join( ' ', definition.Name.Replace( '_', ' ' ).Split( ' ', StringSplitOptions.RemoveEmptyEntries ).Select( x => char.ToUpperInvariant( x[0] ) + x[1..] ) );

		// The body's size decides how big the solid shape is, how heavy the vehicle is and where its weight sits.
		var body = Host.LoadWithout( definition.ModelFile, definition.WheelParts.Concat( definition.HiddenParts ).Concat( definition.Dials.Select( x => x.Part ) )
			.Concat( definition.Seats.Where( x => x.Gunner ).SelectMany( x => x.TurnParts.Concat( x.TipParts ) ) )
			.Concat( definition.AnimatedParts )
			.Distinct( StringComparer.OrdinalIgnoreCase ).ToList(), definition.Material );
		var bounds = body is not null && body.IsValid() && !body.IsError ? body.Bounds : new BBox( new Vector3( -100f, -40f, 10f ), new Vector3( 100f, 40f, 70f ) );

		float hubs = float.MaxValue, radius = 12f;
		foreach ( var part in definition.WheelParts )
		{
			var wheel = Host.LoadPart( definition.ModelFile, part, definition.Material );
			if ( wheel is null || !wheel.IsValid() || wheel.IsError ) continue;
			hubs = MathF.Min( hubs, wheel.Bounds.Center.z );
			radius = MathF.Max( wheel.Bounds.Size.z * 0.5f, 4f );
		}

		// What has no wheels rests on the bottom of its body.
		if ( hubs == float.MaxValue ) hubs = definition.WheelParts.Count == 0 ? bounds.Mins.z : bounds.Mins.z + radius;

		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", title )
			.WithMetadata( "Group", Host.Title )
			.WithMetadata( "PreviewModel", Host.AssetPath( GameMount.ModelPath( definition.ModelFile ) ) );

		using ( builder.Scope() )
		{
			var root = new GameObject( false, title );
			root.NetworkMode = NetworkMode.Object;

			// The solid shape starts at the height of the hubs, leaving the wheels room to work beneath it.
			float floor = MathF.Max( bounds.Mins.z, hubs );
			var mins = new Vector3( bounds.Mins.x, bounds.Mins.y, floor );
			var maxs = new Vector3( bounds.Maxs.x, bounds.Maxs.y, MathF.Max( bounds.Maxs.z, floor + 20f ) );
			var solid = root.AddComponent<BoxCollider>();
			solid.Center = ( mins + maxs ) * 0.5f;
			solid.Scale = maxs - mins;

			var size = ( maxs - mins ) / GameMount.Scale;
			var physics = root.AddComponent<Rigidbody>();
			physics.MassOverride = Math.Clamp( size.x * size.y * size.z * 110f, 900f, 9000f );
			physics.OverrideMassCenter = true;
			physics.MassCenterOverride = new Vector3( ( mins.x + maxs.x ) * 0.5f, 0f, hubs + radius * 0.4f );
			physics.AngularDamping = 0.6f;
			physics.LinearDamping = 0.03f;

			// A chair for every seat the description gives a place to. Without any, one is put in the middle to drive from.
			var places = definition.Seats.ToList();
			if ( places.Count == 0 )
				places.Add( new VehicleDefinition.Seat { Name = "driver", Driver = true, At = definition.SeatAt ?? new Vector3( ( mins.x + maxs.x ) * 0.5f, 0f, floor + 20f ), ExitAt = definition.ExitAt } );
			if ( !places.Any( x => x.Driver ) ) places[0].Driver = true;

			var vehicle = root.AddComponent<MountVehicle>();
			vehicle.Description = _file;

			// What harm does to it is kept by a system of its own.
			root.AddComponent<VehicleDamage>();

			foreach ( var place in places )
			{
				var holder = new GameObject( root, true, "Seat " + place.Name );
				holder.LocalPosition = place.At;
				var eye = new GameObject( holder, true, "Eye" );
				var exit = new GameObject( holder, true, "Exit" );
				var outAt = place.ExitAt ?? new Vector3( place.At.x, place.At.y >= 0f ? maxs.y + 40f : mins.y - 40f, floor );
				exit.LocalPosition = outAt.WithZ( floor + 10f ) - place.At;

				var chair = holder.AddComponent<BaseChair>();
				chair.SeatPosition = holder;
				chair.EyePosition = eye;
				chair.ExitPoints = new[] { exit };
				chair.AllowWeapons = false;

				if ( place.Gunner && place.Driver )
				{
					// A tank's driver aims its gun too: they look from above and behind the turret, all the way round.
					eye.LocalPosition = place.TurnPivot + new Vector3( -170f, 0f, 110f ) - place.At;
					chair.YawRange = new Vector2( -180f, 180f );
					chair.PitchRange = new Vector2( -30f, 40f );
				}
				else if ( place.Gunner )
				{
					// The gunner stands behind the gun and looks along it, and can look all the way round.
					eye.LocalPosition = place.TipPivot + new Vector3( -22f, 0f, 9f ) - place.At;

					// A gun slung under the belly, as an aircraft's chin gun, is watched from beneath it, clear of the hull.
					if ( place.TipPivot.z < bounds.Center.z ) eye.LocalPosition = place.TipPivot + new Vector3( 30f, 0f, -35f ) - place.At;
					chair.SitPose = BaseChair.AnimatorSitPose.Standing;
					chair.YawRange = new Vector2( -180f, 180f );
					chair.PitchRange = new Vector2( -55f, 55f );
					vehicle.GunSeat = chair;
				}
				else
				{
					eye.LocalPosition = place.Driver && definition.EyeAt is { } eyes ? eyes - place.At : Vector3.Up * 30f;
				}

				// Where the game puts the seat's eye, where it says.
				if ( place.EyeAt is { } seen ) eye.LocalPosition = seen - place.At;

				if ( place.Driver && !vehicle.Seat.IsValid() ) vehicle.Seat = chair;
				vehicle.Seats.Add( chair );
			}
		}

		return builder.Create();
	}
}
