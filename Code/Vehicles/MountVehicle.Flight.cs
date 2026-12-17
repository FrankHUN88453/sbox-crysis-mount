using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// What moves a vehicle that is not on wheels: a helicopter or a VTOL held up and steered through the air, a boat
/// floated and driven on the water, with how fast each goes and turns as the installed game's files say. Also the tracks
/// that run round as a tracked vehicle goes, and occupants the game keeps out of sight.
/// </summary>
public sealed partial class MountVehicle
{
	readonly List<ModelRenderer> _treads = new();
	BBox _bodyBox = new( new Vector3( -100f, -40f, 0f ), new Vector3( 100f, 40f, 70f ) );
	float _treadRun;
	float? _groundAt;
	float _sailing;

	void UpdateTreads()
	{
		// The tracks' picture runs round with the ground covered.
		if ( _treads.Count > 0 )
		{
			_treadRun = ( _treadRun + Speed * Time.Delta / ( 2f * GameMount.Scale ) ) % 1f;
			foreach ( var tread in _treads )
				if ( tread.IsValid() ) tread.Attributes.Set( "g_vTexCoordOffset", new Vector2( 0f, _treadRun ) );
		}
	}

	readonly Dictionary<BaseChair, List<ModelRenderer>> _putOutOfSight = new();

	/// <summary>Whoever sits where the game keeps them out of sight, as a tank's driver shut inside, is not drawn.</summary>
	void UpdateOccupants()
	{
		if ( Seats is null || _definition is null ) return;

		for ( int i = 0; i < Seats.Count && i < _definition.Seats.Count; i++ )
		{
			var chair = Seats[i];
			if ( !chair.IsValid() || !_definition.Seats[i].Hidden ) continue;

			var who = chair.IsOccupied ? chair.GetOccupant() : null;
			if ( who.IsValid() && !_putOutOfSight.ContainsKey( chair ) )
			{
				var hidden = who.GameObject.Components.GetAll<ModelRenderer>( FindMode.EnabledInSelfAndDescendants ).Where( x => !x.Tags.Has( "viewmodel" ) ).ToList();
				foreach ( var shown in hidden ) shown.Enabled = false;
				_putOutOfSight[chair] = hidden;
			}
			else if ( !who.IsValid() && _putOutOfSight.Remove( chair, out var back ) )
			{
				foreach ( var shown in back ) if ( shown.IsValid() ) shown.Enabled = true;
			}
		}
	}

	/// <summary>Through the air or on the water, as the vehicle goes.</summary>
	void MoveOffGround()
	{
		var driver = Seat.IsValid() ? Seat.GetOccupant() : null;
		bool mine = driver.IsValid() && !driver.IsProxy;

		if ( mine && IsProxy )
		{
			Network.TakeOwnership();
			return;
		}

		if ( IsProxy ) return;

		Running = !Wrecked && ( mine || Remote is not null );
		Speed = Vector3.Dot( _body.Velocity, WorldRotation.Forward );

		float gas = 0f, side = 0f, climb = 0f;
		Rotation? look = null;
		if ( mine )
		{
			var move = Input.AnalogMove;
			gas = Math.Clamp( move.x, -1f, 1f );
			side = Math.Clamp( move.y, -1f, 1f );
			climb = ( Input.Down( "jump" ) ? 1f : 0f ) - ( Input.Down( "duck" ) ? 1f : 0f );
			look = driver.EyeAngles.ToRotation();
			_body.Sleeping = false;
		}

		if ( Remote is { } told )
		{
			gas = Math.Clamp( told.x, -1f, 1f );
			side = Math.Clamp( told.y, -1f, 1f );
			_body.Sleeping = false;
		}

		_gas = gas;

		if ( _definition.Moves == VehicleDefinition.Movement.Air ) Fly( gas, side, climb, look );
		else Sail( gas, side );
	}

	/// <summary>
	/// Held up while the engine runs, with the pull of the ground taken off it. It goes forward, sideways, up and down as
	/// asked, as fast as the game lets this aircraft, turns its nose to where the pilot looks, and leans into its going.
	/// </summary>
	void Fly( float gas, float side, float climb, Rotation? look )
	{
		bool flying = Running;
		_body.Gravity = !flying;
		if ( !flying )
		{
			_groundAt = null;
			return;
		}

		_groundAt ??= WorldPosition.z;

		var heading = Rotation.FromYaw( WorldRotation.Angles().yaw );
		var want = heading * new Vector3( gas * _definition.FlyForward, side * _definition.FlySideways, 0f ) + Vector3.Up * climb * _definition.FlyUp;

		// It does not climb past the height the game allows above where it rose from.
		if ( WorldPosition.z > _groundAt.Value + _definition.FlyCeiling && want.z > 0f ) want.z = 0f;

		var velocity = _body.Velocity;
		float catchUp = Math.Clamp( Time.Delta * 1.2f, 0f, 1f );
		_body.Velocity = velocity + ( want - velocity ) * catchUp;

		// The nose turns to the look, no faster than the aircraft can turn.
		float yaw = WorldRotation.Angles().yaw;
		float wantYaw = look?.Angles().yaw ?? yaw;
		float turn = Math.Clamp( Angles.NormalizeAngle( wantYaw - yaw ), -_definition.FlyTurn, _definition.FlyTurn );

		// It leans forward to go forward and over to go sideways, and levels out when it hangs still.
		var local = heading.Inverse * _body.Velocity;
		float pitch = Math.Clamp( local.x / MathF.Max( _definition.FlyForward, 1f ), -1f, 1f ) * 12f;
		float roll = Math.Clamp( -local.y / MathF.Max( _definition.FlySideways, 1f ), -1f, 1f ) * 15f;
		var aim = Rotation.From( pitch, yaw + turn * 0.25f, roll );

		// Turned towards that lean and heading by the shortest way round.
		var change = aim * WorldRotation.Inverse;
		if ( change.w < 0f ) change = new Rotation( -change.x, -change.y, -change.z, -change.w );
		float half = MathF.Acos( Math.Clamp( change.w, -1f, 1f ) );
		float sine = MathF.Sin( half );
		var axis = sine > 0.0001f ? new Vector3( change.x, change.y, change.z ) / sine : Vector3.Zero;
		_body.AngularVelocity = axis * ( half * 2f ) * 3f;
	}

	/// <summary>Where the water's surface is under the vehicle, if there is water at all.</summary>
	float? WaterLevel()
	{
		float? level = null;
		foreach ( var water in Scene.GetAllComponents<WaterBody>() )
		{
			if ( !water.IsValid() || !water.Active ) continue;
			float z = water.WorldPosition.z;
			if ( z < WorldPosition.z + 400f && ( level is null || z > level ) ) level = z;
		}

		return level;
	}

	/// <summary>
	/// Floated at its corners by how deep each is in the water, and while afloat driven along and turned as the game's
	/// numbers for the boat say. Out of the water it is a heavy thing on the ground.
	/// </summary>
	void Sail( float gas, float side )
	{
		var water = WaterLevel();
		if ( water is null ) return;

		float mass = _body.Mass;
		float weight = mass * MathF.Abs( Scene.PhysicsWorld.Gravity.z );
		var box = _bodyBox;
		float draft = box.Size.z * 0.35f;
		int wet = 0;

		foreach ( var corner in new[] { new Vector3( box.Maxs.x, box.Maxs.y, box.Mins.z ), new Vector3( box.Maxs.x, box.Mins.y, box.Mins.z ), new Vector3( box.Mins.x, box.Maxs.y, box.Mins.z ), new Vector3( box.Mins.x, box.Mins.y, box.Mins.z ) } )
		{
			var at = WorldTransform.PointToWorld( corner );
			float deep = water.Value - at.z;
			if ( deep <= 0f ) continue;
			wet++;

			// Each corner holds a quarter of the weight when sunk to the waterline, and is damped so the boat settles.
			float lift = weight * 0.25f * Math.Clamp( deep / draft, 0f, 2.5f );
			float sinking = Vector3.Dot( _body.GetVelocityAtPoint( at ), Vector3.Up );
			_body.ApplyForceAt( at, Vector3.Up * ( lift - sinking * mass * 0.25f * 1.5f ) );
		}

		if ( wet == 0 ) return;

		var forward = WorldRotation.Forward.WithZ( 0f ).Normal;
		var across = Vector3.Cross( Vector3.Up, forward ).Normal;
		var velocity = _body.Velocity;
		float along = Vector3.Dot( velocity, forward ), sideways = Vector3.Dot( velocity, across );

		// Pushed along as the throttle says up to its top speed either way; water drags it back and holds it from sliding sideways.
		float limit = gas >= 0f ? _definition.TopSpeed : _definition.ReverseSpeed;
		float room = Math.Clamp( 1f - MathF.Abs( along ) / MathF.Max( limit, 1f ), 0f, 1f );
		// The engine's water drags at whatever floats in it, harder than the game's sea does: the boat keeps its own
		// way through the water, given up only when something stops it.
		float dt = Time.Delta;
		if ( MathF.Abs( _sailing - along ) > 250f ) _sailing = along;
		along = _sailing;
		along += gas * _definition.Pull * MathF.Min( room * 3f, 1f ) * dt;
		along -= along * Math.Clamp( 0.25f * dt, 0f, 1f );
		sideways -= sideways * Math.Clamp( 2.5f * dt, 0f, 1f );
		_sailing = along;
		_body.Velocity = forward * along + across * sideways + Vector3.Up * Vector3.Dot( velocity, Vector3.Up );

		// It turns faster as it goes faster, and the wrong way round going astern.
		float pace = Math.Clamp( MathF.Abs( along ) / MathF.Max( _definition.TopSpeed, 1f ), 0.25f, 1f );
		float rate = side * _definition.SailTurn * MathF.PI / 180f * pace * ( along < -20f ? -1f : 1f );
		float spinning = Vector3.Dot( _body.AngularVelocity, Vector3.Up );
		_body.AngularVelocity += Vector3.Up * ( rate - spinning ) * Math.Clamp( Time.Delta * 3f, 0f, 1f );
	}
}
