using System;
using System.Linq;
using Sandbox;
using CrysisMount.Effects;

namespace CrysisMount.Weapons;

/// <summary>
/// Something a launcher fires that flies until it hits and then goes off: a rocket or a shell.
/// How fast it flies, whether it drops, how far its blast reaches and what it looks like come from the game's ammunition files.
/// </summary>
[Title( "Mounted Rocket" ), Category( "Crysis Mount" ), Icon( "rocket_launch" )]
public sealed class MountedRocket : Component
{
	[Property, Sync] public Vector3 Velocity { get; set; }
	[Property] public float Gravity { get; set; }
	[Property] public float Thrust { get; set; }
	[Property] public float Life { get; set; } = 5f;
	[Property] public float BlastRadius { get; set; } = 300f;
	[Property] public float Damage { get; set; } = 150f;
	[Property, Sync] public string TrailEffect { get; set; } = "";
	[Property] public string BlastEffect { get; set; } = "";
	[Property] public string BlastSound { get; set; } = "";
	[Property] public GameObject Instigator { get; set; }

	TimeSince _fired;
	bool _trailing;
	bool _done;

	protected override void OnStart() => _fired = 0;

	protected override void OnUpdate()
	{
		if ( !_trailing && !string.IsNullOrEmpty( TrailEffect ) )
		{
			_trailing = true;
			EffectPlayer.Play( TrailEffect, WorldPosition, WorldRotation * Rotation.FromYaw( 180f ), GameObject, false, Life, 1f, Life );
		}

		if ( Velocity.Length > 1f ) WorldRotation = Rotation.LookAt( Velocity );
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || _done ) return;

		float step = Time.Delta;
		Velocity += Vector3.Down * Gravity * step;
		if ( Thrust > 0f && Velocity.Length > 1f ) Velocity += Velocity.Normal * Thrust * step;

		var next = WorldPosition + Velocity * step;
		var trace = Scene.Trace.Ray( WorldPosition, next ).WithoutTags( "trigger", "viewmodel", "effect" );
		if ( Instigator.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( Instigator );
		var hit = trace.Run();

		if ( hit.Hit )
		{
			Explode( hit.HitPosition + hit.Normal * 4f, hit.Normal );
			return;
		}

		WorldPosition = next;
		if ( _fired > Life ) Explode( WorldPosition, Vector3.Up );
	}

	void Explode( Vector3 position, Vector3 normal )
	{
		_done = true;
		Detonate( Scene, position, normal, BlastRadius, Damage, Instigator, GameObject, BlastEffect, BlastSound );
		GameObject.Destroy();
	}

	/// <summary>
	/// An explosion: everything in reach is hurt and shoved, less the further from the middle it is,
	/// and everyone sees and hears it.
	/// </summary>
	public static void Detonate( Scene scene, Vector3 position, Vector3 normal, float radius, float damage, GameObject instigator, GameObject source, string effect, string sound )
	{
		if ( !scene.IsValid() ) return;

		foreach ( var touched in scene.FindInPhysics( new Sphere( position, radius ) ).ToList() )
		{
			if ( !touched.IsValid() || touched == source ) continue;

			float distance = touched.WorldPosition.Distance( position );
			float share = Math.Clamp( 1f - distance / radius, 0.1f, 1f );

			var target = touched.Components.Get<Component.IDamageable>( FindMode.EverythingInSelfAndAncestors );
			target?.OnDamage( new DamageInfo( damage * share, instigator, source ) { Position = position, Origin = position, IsExplosion = true } );

			touched.Components.Get<Items.Loose>( FindMode.EverythingInSelfAndAncestors )?.Release();
			var body = touched.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndAncestors );
			if ( body.IsValid() && !body.IsProxy )
				// A blast pushes with a fixed strength: it flings a bucket and only rocks a full drum.
				body.ApplyImpulse( ( touched.WorldPosition - position + Vector3.Up * 20f ).Normal * MathF.Min( 45000f, body.Mass * 700f ) * share );
		}

		// An effect the game doesn't have under that name falls back to its plain rocket blast.
		if ( GameMount.Current?.FindEffect( effect ) is null ) effect = "explosions.rocket.generic";
		Blast( position, normal, effect, sound );
	}

	[Rpc.Broadcast]
	static void Blast( Vector3 position, Vector3 normal, string effect, string sound )
	{
		if ( Application.IsDedicatedServer ) return;

		if ( !string.IsNullOrEmpty( effect ) )
			EffectPlayer.Play( effect, position, Rotation.LookAt( normal ), null, false, 6f, 1f, 1.2f );

		if ( !string.IsNullOrEmpty( sound ) )
		{
			var file = SoundFile.Load( sound );
			if ( file.IsValid() )
			{
				var handle = Sound.PlayFile( file, 1f, 1f );
				if ( handle.IsValid() ) handle.Position = position;
			}
		}

		var flash = new GameObject( true, "Blast light" );
		flash.NetworkMode = NetworkMode.Never;
		flash.Flags |= GameObjectFlags.NotSaved;
		flash.WorldPosition = position + normal * 20f;
		var light = flash.AddComponent<PointLight>();
		light.LightColor = new Color( 1f, 0.7f, 0.35f ) * 12f;
		light.Radius = 900f;
		flash.AddComponent<EffectExpiry>().After = 0.12f;
	}
}
