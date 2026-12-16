using System;
using Sandbox;

namespace CrysisMount.Items;

/// <summary>
/// Something that can be pushed about, but stands still until it is: a level holds hundreds of these, piled
/// on and against each other, and letting them all move from the start costs more than the rest of the level.
/// A shove, a hit or a blast sets one free.
/// </summary>
[Title( "Loose Object" ), Category( "Crysis Mount" ), Icon( "open_with" )]
public sealed class Loose : Component, Component.ICollisionListener, Component.IDamageable
{
	/// <summary>How hard a point of damage shoves, as mass times speed.</summary>
	public const float PushPerDamage = 14f;

	bool _free;

	protected override void OnStart()
	{
		var body = Components.Get<Rigidbody>();
		if ( body.IsValid() && !_free ) body.MotionEnabled = false;
	}

	/// <summary>Let it move from now on.</summary>
	public Rigidbody Release()
	{
		var body = Components.Get<Rigidbody>();
		if ( _free || !body.IsValid() ) return body;

		_free = true;
		body.MotionEnabled = true;
		body.Sleeping = false;
		return body;
	}

	void ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( _free || IsProxy ) return;

		// Only something that is itself moving sets it off: a person walking into it, or another object thrown at it.
		var other = collision.Other.GameObject;
		if ( !other.IsValid() ) return;

		bool person = other.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors ).IsValid();
		var theirs = other.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndAncestors );
		if ( person || ( theirs.IsValid() && theirs.MotionEnabled && theirs.Velocity.Length > 40f ) ) Release();
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( IsProxy ) return;

		// A container under pressure springs a leak where a bullet goes in.
		if ( !damage.IsExplosion && damage.Position != default )
			Components.Get<Leaky>()?.Hole( damage.Position, damage.Origin == default ? damage.Position + Vector3.Up : damage.Origin );

		// Something that can also break takes the hit itself: it knows whether this one finishes it.
		var breakable = Components.Get<Breakable>();
		if ( breakable.IsValid() )
		{
			( (IDamageable)breakable ).OnDamage( damage );
			return;
		}

		var body = Release();
		if ( !body.IsValid() ) return;

		var from = damage.Position == default ? WorldPosition : damage.Position;
		// The push is the same whatever it lands on, so what is heavy barely stirs and what is light is thrown.
		body.ApplyImpulse( ( WorldPosition - from + Vector3.Up * 4f ).Normal * MathF.Min( damage.Damage, 150f ) * PushPerDamage );
	}
}
