using System;
using Sandbox;
using CrysisMount.Effects;

namespace CrysisMount.Items;

/// <summary>
/// Something that can be destroyed. How much it takes, what it is proof against, whether it goes off, how
/// long it burns first and what is left of it all come from the game's own description of the object; the
/// model files carry the broken state alongside the whole one, as a part that remains and pieces that come loose.
/// </summary>
[Title( "Breakable" ), Category( "Crysis Mount" ), Icon( "broken_image" )]
public sealed class Breakable : Component, Component.IDamageable
{
	/// <summary>The game's model file this object shows.</summary>
	[Property] public string File { get; set; } = "";
	[Property] public float Health { get; set; } = 40f;

	/// <summary>Hits weaker than this do nothing to it.</summary>
	[Property] public float Threshold { get; set; }

	/// <summary>Bullets and blows don't harm it; only a blast does.</summary>
	[Property] public bool BulletProof { get; set; }

	/// <summary>Blasts don't harm it.</summary>
	[Property] public bool BlastProof { get; set; }

	/// <summary>Whether it goes off when it breaks, as a drum of fuel does.</summary>
	[Property] public bool Explosive { get; set; }
	[Property] public float BlastRadius { get; set; } = 330f;
	[Property] public float BlastDamage { get; set; } = 160f;
	[Property] public string BlastEffect { get; set; } = "explosions.barrel.explode";
	/// <summary>The game's decal material for the scorch the blast leaves on the ground.</summary>
	[Property] public string BlastDecal { get; set; } = "";

	/// <summary>How long it burns between being finished and going off, and what the burning looks like.</summary>
	[Property] public float Fuse { get; set; }
	[Property] public string BurnEffect { get; set; } = "";

	/// <summary>A model shown in its place once it is destroyed.</summary>
	[Property] public string DestroyedModel { get; set; } = "";

	/// <summary>How long loose pieces lie about, in seconds; zero keeps them.</summary>
	[Property] public float DebrisLife { get; set; }

	bool _broken;

	/// <summary>How many loose pieces may lie about before the oldest are cleared away.</summary>
	const int MostDebris = 400;

	static readonly System.Collections.Generic.Queue<GameObject> Debris = new();

	static void Keep( GameObject piece, float life )
	{
		// The game gives pieces a lifetime of their own; without one they stay until there are too many.
		if ( life > 0f )
		{
			piece.AddComponent<EffectExpiry>().After = life;
			return;
		}

		Debris.Enqueue( piece );
		while ( Debris.Count > MostDebris )
		{
			var oldest = Debris.Dequeue();
			if ( oldest.IsValid() ) oldest.Destroy();
		}
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( IsProxy || _broken ) return;

		var from = damage.Position == default ? WorldPosition : damage.Position;

		// A hit it is proof against, or one too weak to count, still knocks it about.
		bool harmless = damage.Damage < Threshold || ( damage.IsExplosion ? BlastProof : BulletProof );
		if ( harmless )
		{
			Shove( damage, from );
			return;
		}

		if ( _burning )
		{
			// Already alight: more hits bring the end forward, a blast ends it now.
			_goesOff = damage.IsExplosion ? 0f : MathF.Max( 0.2f, _goesOff.Relative - 1f );
			return;
		}

		Health -= damage.Damage;
		if ( Health > 0f )
		{
			Shove( damage, from );
			return;
		}

		// What burns before it goes off does so now; a blast next to it skips the wait.
		if ( Explosive && Fuse > 0.1f && !damage.IsExplosion )
		{
			_burning = true;
			_litBy = damage.Attacker;
			_goesOff = Fuse * Random.Shared.Float( 0.7f, 1f );
			if ( !string.IsNullOrEmpty( BurnEffect ) ) Burn( GameObject, BurnEffect, _goesOff.Relative, FlamePoint( damage.Position ) );
			return;
		}

		Break( from, damage.Attacker );
	}

	void Shove( in DamageInfo damage, Vector3 from )
	{
		var struck = Components.Get<Loose>()?.Release();
		if ( struck.IsValid() ) struck.ApplyImpulse( ( WorldPosition - from + Vector3.Up * 4f ).Normal * MathF.Min( damage.Damage, 150f ) * Loose.PushPerDamage );
	}

	bool _burning;
	TimeUntil _goesOff;
	GameObject _litBy;

	/// <summary>
	/// Where the fire comes out: at the hole the shot made, a little out from the shell so the flame isn't inside the
	/// model, or, with no hole, at the middle of its top. The object's own origin can lie anywhere: at its foot, to one
	/// side, even behind it, so its drawn bounds are what count.
	/// </summary>
	Vector3 FlamePoint( Vector3 hit )
	{
		var bounds = GameObject.GetBounds();
		var middle = bounds.Center;
		if ( hit != default && bounds.Grow( 8f ).Contains( hit ) )
		{
			var outward = ( hit - middle ).WithZ( 0f );
			if ( outward.LengthSquared < 1f ) outward = Vector3.Up;
			return bounds.ClosestPoint( hit ) + outward.Normal * 3f;
		}
		return middle.WithZ( bounds.Maxs.z + 2f );
	}

	[Rpc.Broadcast]
	static void Burn( GameObject burning, string effect, float seconds, Vector3 at )
	{
		if ( !burning.IsValid() || Application.IsDedicatedServer ) return;
		EffectPlayer.Play( effect, at, Rotation.LookAt( Vector3.Up ), burning, false, seconds + 1f, 1f, seconds + 1f );
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || !_burning || _broken || !_goesOff ) return;
		Break( WorldPosition, _litBy );
	}

	void Break( Vector3 from, GameObject attacker )
	{
		if ( _broken ) return;
		_broken = true;
		Shatter( File, DestroyedModel, WorldTransform, from, DebrisLife );

		if ( Explosive )
		{
			// The blast comes from the middle of what was drawn, not from the object's origin, which may lie elsewhere.
			var centre = GameObject.GetBounds().Center;
			GameObject.Enabled = false;
			Weapons.MountedRocket.Detonate( Scene, centre, Vector3.Up, BlastRadius, BlastDamage, attacker, null,
				BlastEffect, $"mount://{GameMount.MountIdent}/sounds/physics/physics_explosions_missiles/missile_explo_close_01.vsnd" );

			// The scorch on whatever it stood on.
			if ( !string.IsNullOrEmpty( BlastDecal ) )
			{
				var ground = Scene.Trace.Ray( centre, centre + Vector3.Down * 200f ).IgnoreGameObjectHierarchy( GameObject ).IgnoreDynamic().Run();
				if ( ground.Hit ) Scorch( BlastDecal, ground.HitPosition, ground.Normal, MathF.Min( BlastRadius / GameMount.Scale * 0.5f, 5f ) );
			}
		}

		GameObject.Destroy();
	}

	[Rpc.Broadcast]
	static void Scorch( string material, Vector3 at, Vector3 normal, float metres )
	{
		if ( Application.IsDedicatedServer ) return;
		Effects.MaterialEffects.PlaceMark( material, at, normal, metres, 0f );
	}

	/// <summary>Every player sees the pieces fall for themselves; they are scenery from then on, not shared objects.</summary>
	[Rpc.Broadcast]
	static void Shatter( string file, string destroyed, Transform at, Vector3 from, float life )
	{
		var mount = GameMount.Current;
		var scene = Game.ActiveScene;
		if ( mount is null || !scene.IsValid() || Application.IsDedicatedServer ) return;

		// A model of the wreck, where the game has one, stands where the object stood.
		if ( !string.IsNullOrEmpty( destroyed ) )
		{
			var wreck = Model.Load( destroyed );
			if ( wreck.IsValid() && !wreck.IsError )
			{
				var left = new GameObject( true, "Wreck" );
				left.NetworkMode = NetworkMode.Never;
				left.Flags |= GameObjectFlags.NotSaved;
				left.WorldTransform = at;
				left.AddComponent<ModelRenderer>().Model = wreck;
				left.AddComponent<ModelCollider>().Model = wreck;
			}
		}

		foreach ( var part in mount.BrokenParts( file ) )
		{
			var model = mount.LoadPart( file, part );
			if ( model is null || !model.IsValid() || model.IsError ) continue;

			bool stays = part.TrimStart( '$' ).StartsWith( "remain", StringComparison.OrdinalIgnoreCase );

			// What remains and a wreck model would stand in the same place; the wreck wins.
			if ( stays && !string.IsNullOrEmpty( destroyed ) ) continue;

			var go = new GameObject( true, part );
			go.NetworkMode = NetworkMode.Never;
			go.Flags |= GameObjectFlags.NotSaved;
			go.WorldTransform = at;
			go.AddComponent<ModelRenderer>().Model = model;
			go.AddComponent<ModelCollider>().Model = model;

			var body = go.AddComponent<Rigidbody>();
			if ( stays )
			{
				body.StartAsleep = true;
				continue;
			}

			// Pieces are thrown away from where the blow landed.
			var centre = at.PointToWorld( model.Bounds.Center );
			var away = ( centre - from ).Normal + Vector3.Up * 0.4f + Vector3.Random * 0.3f;
			body.Velocity = away.Normal * Random.Shared.Float( 90f, 220f );
			body.AngularVelocity = Vector3.Random * 6f;
			Keep( go, life );
		}
	}
}
