using System;
using Sandbox;

namespace CrysisMount.Weapons;

public sealed partial class MountedWeapon
{
	/// <summary>Whether this only strikes, as bare hands do. How hard, how far and how soon come from the game's files.</summary>
	[Property] public bool Melee { get; set; }
	[Property] public float MeleeDamage { get; set; } = 30f;
	[Property] public float MeleeRange { get; set; } = 80f;
	[Property] public float MeleeDelay { get; set; } = 0.13f;
	[Property] public float MeleeImpulse { get; set; } = 100f;

	bool _leftNext;
	bool _striking;
	TimeUntil _lands;

	/// <summary>Throw a punch: the animation starts now, the blow lands a moment later, as the game's files time it.</summary>
	void Punch()
	{
		SetNextFire( PrimaryDelay );

		// Left and right take turns.
		var animator = Animator;
		string side = _leftNext ? "left" : "right";
		_leftNext = !_leftNext;
		string swing = animator.IsValid() ? animator.FindWith( "punch_" + side, "_01" ) ?? animator.FindWith( "punch", side ) : null;
		if ( swing is not null ) animator.PlayNamed( 1f, swing );

		_striking = true;
		_lands = MeleeDelay;
	}

	void UpdateMelee()
	{
		if ( !Melee || !_striking || !_lands ) return;
		_striking = false;
		if ( IsProxy || !Owner.IsValid() ) return;

		var ray = AimRay;
		var hit = Scene.Trace.Ray( ray.Position, ray.Position + ray.Forward * MeleeRange )
			.Radius( 6f )
			.IgnoreGameObjectHierarchy( Owner.GameObject )
			.WithoutTags( "player", "water", "viewmodel" )
			.Run();
		if ( !hit.Hit ) return;

		// A suit in its strength mode puts its energy behind the blow.
		var suit = Suit.ExoSuit.Of( Owner.GameObject );
		bool strong = suit.IsValid() && suit.Mode == Suit.SuitMode.Force && suit.Spend( 12f ) > 0f;
		float power = strong ? 3f : 1f;

		Play( $"mount://{GameMount.MountIdent}/sounds/interface/interface_combined/suit_punch_1{Random.Shared.Next( 1, 6 )}.vsnd", 0.8f, Random.Shared.Float( 0.95f, 1.05f ) );
		Land( hit.GameObject, hit.HitPosition, ray.Forward, MeleeDamage * power, MeleeImpulse * power );
	}

	[Rpc.Host]
	void Land( GameObject struck, Vector3 at, Vector3 direction, float damage, float impulse )
	{
		if ( !Rpc.Caller.IsHost && Rpc.Caller != Network.Owner ) return;
		if ( !struck.IsValid() ) return;

		var target = struck.Components.Get<IDamageable>( FindMode.EverythingInSelfAndAncestors );
		target?.OnDamage( new DamageInfo( damage, Owner.IsValid() ? Owner.GameObject : null, GameObject ) { Position = at, Origin = at - direction * 40f } );

		// The shove is the same whatever it lands on: light things fly, heavy ones barely stir.
		if ( !struck.IsValid() ) return;
		var body = struck.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndAncestors );
		if ( body.IsValid() && body.MotionEnabled ) body.ApplyImpulseAt( at, direction * impulse * GameMount.Scale );
	}
}
