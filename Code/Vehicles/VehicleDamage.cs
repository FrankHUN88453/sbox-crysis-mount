using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Effects;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// The mount's own damage system for its vehicles, kept apart from the driving. A vehicle is made of parts that
/// are worn down one by one, each as sturdy as the installed game says it is: the hull, the engine, each tyre and
/// the fuel tank. What is hit is what is hurt. A hurt engine smokes and then pulls weakly and then not at all; a
/// tyre shot through goes flat and drags; a fuel tank shot through burns and then goes up; and when the hull is
/// worn out the whole vehicle blows up, throws everyone out and is left a wreck.
/// </summary>
[Title( "Vehicle Damage" ), Category( "Crysis Mount" ), Icon( "car_crash" )]
public sealed class VehicleDamage : Component, Component.IDamageable
{
	public enum Part { Hull, Engine, Tank, Tyre }

	/// <summary>What is left of each part, from 1 when whole to 0 when gone.</summary>
	[Sync] public float Hull { get; set; } = 1f;
	[Sync] public float Engine { get; set; } = 1f;
	[Sync] public float Tank { get; set; } = 1f;

	/// <summary>Which tyres are flat, one bit for each wheel in the order the vehicle has them.</summary>
	[Sync] public int FlatTyres { get; set; }

	/// <summary>Whether the fuel tank is burning, and so about to go up.</summary>
	[Sync] public bool TankBurning { get; set; }

	/// <summary>Whether the vehicle has been destroyed.</summary>
	[Sync] public bool Wrecked { get; set; }

	/// <summary>How many times the installed game's figures are multiplied to make a part's strength here.</summary>
	public static float Sturdiness { get; set; } = 4f;

	/// <summary>How much of a bullet's harm reaches the hull; the softer parts take it in full.</summary>
	public static float BulletShare { get; set; } = 0.3f;

	/// <summary>How much of its pull the engine still gives.</summary>
	public float Power => Wrecked || Engine <= 0f ? 0f : Engine < 0.25f ? 0.5f : 1f;

	public bool TyreFlat( int wheel ) => wheel is >= 0 and < 30 && ( FlatTyres & ( 1 << wheel ) ) != 0;

	MountVehicle _vehicle;
	Rigidbody _body;
	VehicleDefinition _definition;
	float[] _tyres;
	GameObject _smoke, _fire;
	int _smoking = -1;
	bool _fireShown;
	TimeSince _sinceWrecked;
	Vector3 _lastVelocity;
	TimeUntil _tankGoesUp;
	GameObject _litBy;

	VehicleDefinition Definition()
	{
		if ( _definition is not null ) return _definition;
		_vehicle ??= Components.Get<MountVehicle>();
		_body ??= Components.Get<Rigidbody>();
		if ( !_vehicle.IsValid() ) return null;
		_definition = VehicleDefinition.Read( GameMount.Current, _vehicle.Description );
		if ( _definition is not null ) _tyres = Enumerable.Repeat( 1f, Math.Max( _definition.WheelParts.Count, 1 ) ).ToArray();
		return _definition;
	}

	float StrengthOf( Part part )
	{
		var definition = Definition();
		float said = part switch
		{
			Part.Engine => definition?.EngineStrength ?? 150f,
			Part.Tank => definition?.TankStrength ?? 60f,
			Part.Tyre => definition?.TyreStrength ?? 100f,
			_ => definition?.Strength ?? 200f,
		};
		return MathF.Max( said * Sturdiness, 20f );
	}

	/// <summary>Which part a hit at this place lands on: a tyre it strikes, the engine or the tank if it is inside theirs, the hull otherwise.</summary>
	public (Part Part, int Wheel) PartAt( Vector3 worldPosition )
	{
		var definition = Definition();
		if ( definition is null || !_vehicle.IsValid() ) return (Part.Hull, -1);

		var at = WorldTransform.PointToLocal( worldPosition );
		for ( int i = 0; i < _vehicle.WheelCount; i++ )
		{
			if ( ( _vehicle.WheelRest( i ) - at ).Length < _vehicle.WheelRadius( i ) * 1.15f ) return (Part.Tyre, i);
		}

		if ( definition.TankBox is { } tank && tank.Contains( at ) ) return (Part.Tank, -1);
		if ( definition.EngineBox is { } engine && engine.Contains( at ) ) return (Part.Engine, -1);
		return (Part.Hull, -1);
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( Wrecked || damage.Damage <= 0f ) return;

		if ( damage.IsExplosion )
		{
			// A blast shakes the whole vehicle: the hull most, the engine too, and any tyre it goes off beside.
			Hurt( Part.Hull, -1, damage.Damage * 1.5f, damage.Attacker );
			Hurt( Part.Engine, -1, damage.Damage * 0.6f, damage.Attacker );
			if ( _vehicle.IsValid() )
			{
				var at = WorldTransform.PointToLocal( damage.Position );
				for ( int i = 0; i < _vehicle.WheelCount; i++ )
					if ( ( _vehicle.WheelRest( i ) - at ).Length < 90f ) Hurt( Part.Tyre, i, damage.Damage, damage.Attacker );
			}

			return;
		}

		var (part, wheel) = PartAt( damage.Position );
		Hurt( part, wheel, damage.Damage * ( part == Part.Hull ? BulletShare : 1f ), damage.Attacker );

		// Whatever is hit, the hull around it takes a little of it too.
		if ( part is Part.Engine or Part.Tank ) Hurt( Part.Hull, -1, damage.Damage * BulletShare * 0.5f, damage.Attacker );
	}

	/// <summary>Take this much off a part, in the measure harm is dealt in, on the machine that runs the vehicle.</summary>
	[Rpc.Owner]
	public void Hurt( Part part, int wheel, float amount, GameObject attacker )
	{
		if ( Wrecked || amount <= 0f || Definition() is null ) return;
		float off = amount / StrengthOf( part );

		switch ( part )
		{
			case Part.Engine:
				Engine = MathF.Max( Engine - off, 0f );
				break;

			case Part.Tank:
				if ( _definition.TankBox is null ) goto default;
				Tank = MathF.Max( Tank - off, 0f );
				if ( Tank <= 0f && !TankBurning )
				{
					// A holed tank burns a few moments before it goes.
					TankBurning = true;
					_tankGoesUp = 3.5f;
					_litBy = attacker;
				}

				break;

			case Part.Tyre:
				if ( _tyres is null || wheel < 0 || wheel >= _tyres.Length ) break;
				_tyres[wheel] = MathF.Max( _tyres[wheel] - off, 0f );
				if ( _tyres[wheel] <= 0f ) FlatTyres |= 1 << wheel;
				break;

			default:
				Hull = MathF.Max( Hull - off, 0f );
				if ( Hull <= 0f ) Wreck( attacker );
				break;
		}
	}

	/// <summary>Make every part whole again.</summary>
	[Rpc.Owner]
	public void Mend()
	{
		if ( Wrecked ) return;
		Hull = Engine = Tank = 1f;
		FlatTyres = 0;
		TankBurning = false;
		if ( _tyres is not null ) Array.Fill( _tyres, 1f );
	}

	void Wreck( GameObject attacker )
	{
		if ( Wrecked ) return;
		Wrecked = true;
		TankBurning = false;

		if ( _vehicle.IsValid() ) _vehicle.ThrowEveryoneOut();

		var centre = WorldTransform.PointToWorld( _definition?.BlastAt ?? Vector3.Up * 40f );
		Weapons.MountedRocket.Detonate( Scene, centre, Vector3.Up, 6f * GameMount.Scale, 140f, attacker, GameObject,
			_definition?.BlastEffect ?? "explosions.rocket.generic",
			$"mount://{GameMount.MountIdent}/sounds/physics/physics_combined/vehicle_explo_big_close_01.vsnd" );

		if ( _body.IsValid() )
		{
			_body.Sleeping = false;
			_body.ApplyImpulse( ( Vector3.Up + WorldRotation.Forward * 0.1f ) * _body.Mass * 260f );
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || Wrecked || Definition() is null ) return;

		// A hard knock: the speed lost between one moment and the next, beyond what braking could take off.
		if ( _body.IsValid() )
		{
			float lost = ( _lastVelocity - _body.Velocity ).Length;
			_lastVelocity = _body.Velocity;
			if ( lost > 320f )
			{
				float knock = ( lost - 320f ) * 0.5f;
				Hurt( Part.Hull, -1, knock, null );
				Hurt( Part.Engine, -1, knock * 0.4f, null );
			}
		}

		if ( TankBurning && _tankGoesUp ) Wreck( _litBy );
	}

	protected override void OnUpdate()
	{
		var definition = Definition();
		if ( definition is null || Application.IsDedicatedServer ) return;

		// The engine shows how it is: a little smoke when hurt, thick smoke when badly hurt, and the wreck smoulders.
		int smoking = Wrecked ? 3 : Engine < 0.25f ? 2 : Engine < 0.5f || Hull < 0.3f ? 1 : 0;
		// An effect plays out and ends, so smoke that should go on is begun again when it does; a wreck smoulders
		// for a while and then is left in peace.
		if ( smoking == 3 && _smoking != 3 ) _sinceWrecked = 0f;
		bool ended = smoking > 0 && !_smoke.IsValid() && ( smoking < 3 || _sinceWrecked < 60f );
		if ( smoking != _smoking || ended )
		{
			_smoking = smoking;
			if ( _smoke.IsValid() ) _smoke.Destroy();
			_smoke = null;

			string effect = smoking == 1 ? definition.LightSmoke : smoking >= 2 ? definition.HeavySmoke ?? definition.LightSmoke : null;
			if ( effect is not null )
			{
				var at = WorldTransform.PointToWorld( smoking == 3 ? definition.BlastAt : definition.SmokeAt );
				float lasts = 30f;
				_smoke = EffectPlayer.Play( effect, at, Rotation.LookAt( Vector3.Up ), GameObject, false, lasts, 1f, lasts );
			}
		}

		if ( TankBurning != _fireShown )
		{
			_fireShown = TankBurning;
			if ( _fire.IsValid() ) _fire.Destroy();
			_fire = null;
			if ( TankBurning && definition.TankFire is not null && definition.TankBox is { } tank )
				_fire = EffectPlayer.Play( definition.TankFire, WorldTransform.PointToWorld( tank.Center ), Rotation.LookAt( Vector3.Up ), GameObject, false, 8f, 1f, 8f );
		}
	}

	protected override void OnDestroy()
	{
		if ( _smoke.IsValid() ) _smoke.Destroy();
		if ( _fire.IsValid() ) _fire.Destroy();
	}
}
