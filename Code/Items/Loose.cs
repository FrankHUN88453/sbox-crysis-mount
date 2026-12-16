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
		body.ApplyImpulse( ( WorldPosition - from + Vector3.Up * 4f ).Normal * body.Mass * MathF.Min( damage.Damage * 6f, 500f ) );
	}
}
