using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// The mount's own wheeled vehicle. The body and the wheels are parts of a model the installed game has; how the
/// vehicle rides and drives is worked out here: each wheel feels for the ground beneath it and holds the body up
/// on a spring, grips sideways, and pushes or brakes along the way it points. Whoever sits in its seat drives it.
/// </summary>
[Title( "Mount Vehicle" ), Category( "Crysis Mount" ), Icon( "directions_car" )]
public sealed partial class MountVehicle : Component
{
	/// <summary>The file of the installed game that describes this vehicle.</summary>
	[Property] public string Description { get; set; }

	[Property] public BaseChair Seat { get; set; }

	sealed class Wheel
	{
		public GameObject Pivot;
		public Vector3 Rest;
		public float Radius;
		public bool Steers;
		public float Spin;
		public float Sunk;
		public bool Grounded;
		public bool Flat;
	}

	sealed class Needle
	{
		public GameObject Pivot;
		public VehicleDefinition.Dial Dial;
		public float Shown;
	}

	readonly List<Wheel> _wheels = new();
	readonly List<Needle> _needles = new();

	/// <summary>How hard the engine is working, from idling at 0 to flat out at 1; what the rev needle and the engine's sound go by.</summary>
	public float Revs { get; private set; }

	/// <summary>Whether the engine is running: someone is in the seat, or it is driven from code.</summary>
	public bool Running { get; private set; }

	float _gas;
	VehicleDefinition _definition;
	Rigidbody _body;
	GameObject _shown;
	float _steer;
	bool _built;

	/// <summary>Which way round the needles turn as they rise: 1 or -1.</summary>
	public static float NeedleTurn { get; set; } = 1f;

	/// <summary>Forward speed in scene units a second; negative backwards.</summary>
	public float Speed { get; private set; }

	public bool Driven => Seat.IsValid() && Seat.IsOccupied;

	/// <summary>Drive it from code instead of from the seat: how hard to pull (-1 to 1) and which way to turn (1 is left). Null leaves it to the driver.</summary>
	public Vector2? Remote { get; set; }

	protected override void OnStart()
	{
		_body = Components.Get<Rigidbody>();
		Build();

		// A vehicle is painted metal and glass: it needs surroundings to mirror wherever it is put.
		Levels.MountReflections.Ensure( Scene );
	}

	protected override void OnDestroy()
	{
		StopSounds();
		RemoveTurretExtras();
		RemoveDamageExtras();
		RemoveLamps();
		if ( _shown.IsValid() ) _shown.Destroy();
	}

	protected override void OnDisabled() => StopSounds();

	/// <summary>The body and the wheels, shown on every machine from its own copy of the game's files.</summary>
	void Build()
	{
		if ( _built ) return;
		_built = true;

		var mount = GameMount.Current;
		_definition = VehicleDefinition.Read( mount, Description );
		if ( _definition is null ) return;

		_shown = new GameObject( GameObject, true, "Shown" );
		_shown.NetworkMode = NetworkMode.Never;
		_shown.Flags |= GameObjectFlags.NotSaved;

		var left = _definition.WheelParts.Concat( _definition.HiddenParts ).Concat( _definition.Dials.Select( x => x.Part ) )
			.Concat( _definition.Seats.Where( x => x.Gunner ).SelectMany( x => x.TurnParts.Concat( x.TipParts ) ) )
			.Concat( _definition.AnimatedParts )
			.Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
		var body = mount.LoadWithout( _definition.ModelFile, left, _definition.Material );
		if ( body is not null && body.IsValid() && !body.IsError )
		{
			new GameObject( _shown, true, "Body" ).AddComponent<ModelRenderer>().Model = body;
			_bodyBox = body.Bounds;
		}

		foreach ( var part in _definition.WheelParts )
		{
			var model = mount.LoadPart( _definition.ModelFile, part, _definition.Material );
			if ( model is null || !model.IsValid() || model.IsError ) continue;

			// The part lies where the wheel is on the vehicle, so it is hung on a pivot at its middle to turn about.
			var centre = model.Bounds.Center;
			var pivot = new GameObject( _shown, true, part );
			pivot.LocalPosition = centre;
			var drawn = new GameObject( pivot, true, "Wheel" );
			drawn.LocalPosition = -centre;
			drawn.AddComponent<ModelRenderer>().Model = model;

			_wheels.Add( new Wheel { Pivot = pivot, Rest = centre, Radius = MathF.Max( model.Bounds.Size.z * 0.5f, 4f ) } );
		}

		BuildTurrets( mount );
		BuildMotions( mount );
		BuildLamps();

		// The tracks, models of their own that lie along the vehicle as the game made them.
		float trackBottom = float.MaxValue;
		foreach ( var tread in _definition.TreadFiles )
		{
			// Shown as the mesh lies in the file: on its bones the game moves it with the wheels, which here stay put.
			var model = mount.LoadWithout( tread, Array.Empty<string>() );
			if ( model is null || !model.IsValid() || model.IsError ) continue;
			var drawn = new GameObject( _shown, true, "Track " + System.IO.Path.GetFileNameWithoutExtension( tread ) );
			var shownTrack = drawn.AddComponent<ModelRenderer>();
			shownTrack.Model = model;
			_treads.Add( shownTrack );
			trackBottom = MathF.Min( trackBottom, model.Bounds.Mins.z );
		}

		// The needles of the dashboard, each hung where it turns.
		foreach ( var dial in _definition.Dials )
		{
			var model = mount.LoadPart( _definition.ModelFile, dial.Part, _definition.Material );
			if ( model is null || !model.IsValid() || model.IsError ) continue;

			var pivot = new GameObject( _shown, true, dial.Part );
			pivot.LocalPosition = dial.Pivot;
			var drawn = new GameObject( pivot, true, "Needle" );
			drawn.LocalPosition = -dial.Pivot;
			drawn.AddComponent<ModelRenderer>().Model = model;
			_needles.Add( new Needle { Pivot = pivot, Dial = dial } );
		}

		if ( _wheels.Count == 0 ) return;

		// A tracked vehicle rides on its tracks, which run beneath the wheels: each wheel reaches down to the track's
		// underside, so the track and not the wheel meets the ground. It turns by driving its tracks apart; no wheel steers.
		if ( _definition.Tracked )
		{
			if ( trackBottom < float.MaxValue )
			{
				foreach ( var wheel in _wheels )
				{
					float under = wheel.Rest.z - wheel.Radius - trackBottom;
					if ( under > 0f && under < 40f ) wheel.Radius += under;
				}
			}

			return;
		}

		// The wheels ahead of the middle steer.
		float middle = ( _wheels.Max( x => x.Rest.x ) + _wheels.Min( x => x.Rest.x ) ) * 0.5f;
		foreach ( var wheel in _wheels ) wheel.Steers = wheel.Rest.x > middle + 4f;
	}

	protected override void OnFixedUpdate()
	{
		if ( !_body.IsValid() || _definition is null ) return;
		if ( _definition.Moves != VehicleDefinition.Movement.Ground )
		{
			MoveOffGround();
			return;
		}

		if ( _wheels.Count == 0 ) return;

		var driver = Seat.IsValid() ? Seat.GetOccupant() : null;
		bool mine = driver.IsValid() && !driver.IsProxy;

		// Whoever drives runs the vehicle on their own machine, so it answers them at once.
		if ( mine && IsProxy )
		{
			Network.TakeOwnership();
			return;
		}

		if ( IsProxy ) return;

		// A wreck neither rides on its wheels nor drives; it lies where it fell.
		if ( Wrecked )
		{
			Running = false;
			return;
		}

		float gas = 0f, turn = 0f;
		bool handbrake = !driver.IsValid();
		if ( mine )
		{
			var move = Input.AnalogMove;
			gas = Math.Clamp( move.x, -1f, 1f );
			turn = Math.Clamp( move.y, -1f, 1f );
			handbrake = Input.Down( "jump" );
			_body.Sleeping = false;
		}

		if ( Remote is { } told )
		{
			gas = Math.Clamp( told.x, -1f, 1f );
			turn = Math.Clamp( told.y, -1f, 1f );
			handbrake = false;
			_body.Sleeping = false;
		}

		_gas = gas;
		Running = mine || Remote is not null;
		if ( mine && Input.Pressed( "attack1" ) && !DriverAims ) Horn();

		var rotation = WorldRotation;
		Vector3 up = rotation.Up, forward = rotation.Forward;
		Speed = Vector3.Dot( _body.Velocity, forward );

		// Less lock the faster it goes, so it stays on the road at speed.
		float fast = Math.Clamp( MathF.Abs( Speed ) / MathF.Max( _definition.TopSpeed, 1f ), 0f, 1f );
		float wanted = _definition.Tracked ? 0f : turn * ( 34f - 22f * fast );
		_steer += Math.Clamp( wanted - _steer, -140f * Time.Delta, 140f * Time.Delta );

		float mass = _body.Mass;
		float weight = mass * MathF.Abs( Scene.PhysicsWorld.Gravity.z );
		float travel = _definition.Travel;
		float share = 1f / _wheels.Count;

		// Each spring holds its share of the weight when sunk half way, and is damped so the body settles.
		float stiff = weight * share / ( travel * 0.5f );
		float damp = 2f * 0.55f * MathF.Sqrt( stiff * mass * share );

		var harm = Damage;
		for ( int i = 0; i < _wheels.Count; i++ ) _wheels[i].Flat = harm.IsValid() && harm.TyreFlat( i );

		foreach ( var wheel in _wheels )
		{
			var top = WorldTransform.PointToWorld( wheel.Rest ) + up * travel * 0.5f;

			// A flat tyre rides on its rim: lower, with little hold on the road, and dragging.
			float reach = travel + wheel.Radius * ( wheel.Flat ? 0.8f : 1f );
			var hit = Scene.Trace.Ray( top, top - up * reach )
				.IgnoreGameObjectHierarchy( GameObject )
				.WithoutTags( "player", "trigger", "viewmodel", "effect" )
				.Run();

			wheel.Grounded = hit.Hit;
			if ( !hit.Hit )
			{
				wheel.Sunk = 0f;
				continue;
			}

			wheel.Sunk = Math.Clamp( reach - hit.Distance, 0f, travel );
			var at = hit.HitPosition;
			var moving = _body.GetVelocityAtPoint( at );

			// A track slides sideways as the vehicle turns on the spot; only how the whole of it moves is held.
			var held_ = _definition.Tracked ? _body.Velocity : moving;

			float load = MathF.Max( stiff * wheel.Sunk - damp * Vector3.Dot( moving, up ), 0f );
			_body.ApplyForceAt( at, hit.Normal * load );

			// Along the ground: the way the wheel points, and across it.
			var heading = wheel.Steers ? rotation * Rotation.FromYaw( _steer ) : rotation;
			var along = ( heading.Forward - hit.Normal * Vector3.Dot( heading.Forward, hit.Normal ) ).Normal;
			var across = Vector3.Cross( hit.Normal, along ).Normal;
			float rolling = Vector3.Dot( held_, along ), sliding = Vector3.Dot( held_, across );

			float push = 0f;
			bool against = gas != 0f && MathF.Sign( gas ) != MathF.Sign( rolling ) && MathF.Abs( rolling ) > 40f;
			if ( handbrake )
			{
				// Braked wheels hold: against the slope's pull as well as against rolling, so that a vehicle left on
				// a hillside stays where it was left rather than creeping down it.
				float downhill = Vector3.Dot( Scene.PhysicsWorld.Gravity, along );
				push = -downhill * mass * share - rolling * mass * share * 8f;
			}
			else if ( against )
			{
				push = -rolling * mass * share * 5f;
			}
			else if ( gas != 0f )
			{
				float limit = gas > 0f ? _definition.TopSpeed : _definition.ReverseSpeed;
				float room = Math.Clamp( 1f - MathF.Abs( rolling ) / limit, 0f, 1f );
				push = gas * _definition.Pull * EnginePull * mass * share * MathF.Min( room * 3f, 1f );
			}
			else
			{
				push = -rolling * mass * share * 0.35f;
			}

			float grip = -sliding * mass * share * ( wheel.Flat ? 3f : 9f );
			// Standing still on a slope, the tyres hold it from sliding sideways down it too.
			if ( handbrake ) grip -= Vector3.Dot( Scene.PhysicsWorld.Gravity, across ) * mass * share;
			if ( wheel.Flat ) push -= rolling * mass * share * 0.9f;

			// A tyre can only hold so much before it lets go, and less the lighter it presses.
			var held = along * push + across * grip;
			float most = load * 1.25f;
			if ( held.Length > most && held.Length > 0.001f ) held = held.Normal * most;

			// Pushed at the hub rather than at the road, so that turning does not tip the body over.
			_body.ApplyForceAt( at + up * wheel.Radius * 0.75f, held );
		}

		// Driving the tracks apart turns it about its middle, slower the faster it goes; let go, it stops turning.
		if ( _definition.Tracked && _wheels.Any( x => x.Grounded ) )
		{
			float spinning = Vector3.Dot( _body.AngularVelocity, up );
			float rate = turn * MathF.PI / 180f * ( 50f - 20f * fast ) * ( gas < -0.1f ? -1f : 1f );
			var change = up * ( rate - spinning ) * Math.Clamp( Time.Delta * 6f, 0f, 1f );
			_body.AngularVelocity += change;
		}
	}

	protected override void OnUpdate()
	{
		if ( _definition is null ) return;
		UpdateTreads();
		UpdateMotions();
		UpdateLamps();
		UpdateOccupants();

		var forward = WorldRotation.Forward;
		float speed = _body.IsValid() ? Vector3.Dot( _body.Velocity, forward ) : 0f;
		float travel = _definition.Travel;

		// On other machines the engine is taken to run while someone sits in the vehicle.
		if ( IsProxy ) Running = Driven;
		if ( Wrecked ) Running = false;

		// The engine works harder the faster it goes, and at once when the pedal goes down.
		float pace = Math.Clamp( MathF.Abs( speed ) / MathF.Max( _definition.TopSpeed, 1f ), 0f, 1f );
		float wantRevs = Running ? Math.Clamp( pace * 0.8f + MathF.Abs( IsProxy ? 0f : _gas ) * 0.2f, 0f, 1f ) : 0f;
		Revs += ( wantRevs - Revs ) * Math.Clamp( Time.Delta * 4f, 0f, 1f );

		foreach ( var needle in _needles )
		{
			if ( !needle.Pivot.IsValid() ) continue;
			float show = needle.Dial.Engine ? ( Running ? 0.12f + Revs * 0.88f : 0f ) : pace;
			needle.Shown += ( show - needle.Shown ) * Math.Clamp( Time.Delta * 8f, 0f, 1f );
			needle.Pivot.LocalRotation = Rotation.FromAxis( needle.Dial.Axis, -needle.Dial.Sweep * needle.Shown * NeedleTurn );
		}

		UpdateDamage();
		UpdateSounds();
		UpdateTurret();

		foreach ( var wheel in _wheels )
		{
			if ( !wheel.Pivot.IsValid() ) continue;

			// On proxies nothing is felt for; the wheels sit where they rest.
			float sunk = IsProxy ? travel * 0.5f : wheel.Grounded ? wheel.Sunk : 0f;
			wheel.Spin += speed / wheel.Radius * Time.Delta * ( 180f / MathF.PI );
			wheel.Spin %= 360f;

			// The wheels of a tracked vehicle stay inside the track, which does not give with them.
			var place = _definition.Tracked ? wheel.Rest : wheel.Rest + Vector3.Up * ( sunk - travel * 0.5f );
			wheel.Pivot.LocalPosition = wheel.Pivot.LocalPosition.LerpTo( place, Math.Clamp( Time.Delta * 18f, 0f, 1f ) );
			wheel.Pivot.LocalRotation = Rotation.FromYaw( wheel.Steers ? _steer : 0f ) * Rotation.FromPitch( wheel.Spin );
		}
	}
}
