using System;
using Sandbox;
using CrysisMount.Effects;

namespace CrysisMount.Items;

/// <summary>
/// Something that falls apart when it has taken enough damage. The game's model files carry the broken state
/// alongside the whole one: a part that remains standing and pieces that come loose. Those replace the object.
/// </summary>
[Title( "Breakable" ), Category( "Crysis Mount" ), Icon( "broken_image" )]
public sealed class Breakable : Component, Component.IDamageable
{
	/// <summary>The game's model file this object shows.</summary>
	[Property] public string File { get; set; } = "";
	[Property] public float Health { get; set; } = 40f;

	/// <summary>Whether it goes off when it breaks, as a drum of fuel does.</summary>
	[Property] public bool Explosive { get; set; }

	bool _broken;

	/// <summary>How many loose pieces may lie about before the oldest are cleared away.</summary>
	const int MostDebris = 400;

	static readonly System.Collections.Generic.Queue<GameObject> Debris = new();

	/// <summary>Debris stays for good, until there is so much of it that the oldest has to make room.</summary>
	static void Keep( GameObject piece )
	{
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

		if ( Explosive && Ignite( damage ) ) return;

		Health -= damage.Damage;
		if ( Health > 0f )
		{
			// Not broken yet, but a hit still knocks it about.
			var struck = Components.Get<Loose>()?.Release();
			var origin = damage.Position == default ? WorldPosition : damage.Position;
			if ( struck.IsValid() ) struck.ApplyImpulse( ( WorldPosition - origin + Vector3.Up * 4f ).Normal * MathF.Min( damage.Damage, 150f ) * Loose.PushPerDamage );
			return;
		}

		Break( damage.Position == default ? WorldPosition : damage.Position, damage.Attacker );
	}

	bool _burning;
	TimeUntil _goesOff;
	GameObject _litBy;

	/// <summary>
	/// A drum of fuel that is hit catches fire first and goes off a few seconds later; more hits bring that
	/// forward, and a blast next to it sets it off at once.
	/// </summary>
	bool Ignite( in DamageInfo damage )
	{
		if ( damage.Damage >= 60f ) return false;

		if ( _burning )
		{
			_goesOff = MathF.Max( 0.2f, _goesOff.Relative - 1f );
			return true;
		}

		_burning = true;
		_litBy = damage.Attacker;
		_goesOff = Random.Shared.Float( 3f, 5f );
		Burn( GameObject, _goesOff.Relative );
		return true;
	}

	[Rpc.Broadcast]
	static void Burn( GameObject drum, float seconds )
	{
		if ( !drum.IsValid() || Application.IsDedicatedServer ) return;
		EffectPlayer.Play( "explosions.barrel.burning", drum.WorldPosition + Vector3.Up * 30f, Rotation.LookAt( Vector3.Up ), drum, false, seconds + 1f, 1f, seconds + 1f );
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
		Shatter( File, WorldTransform, from );

		if ( Explosive )
		{
			var centre = WorldPosition + Vector3.Up * 20f;
			GameObject.Enabled = false;
			Weapons.MountedRocket.Detonate( Scene, centre, Vector3.Up, 330f, 160f, attacker, null,
				"explosions.barrel.explode", $"mount://{GameMount.MountIdent}/sounds/physics/physics_explosions_missiles/missile_explo_close_01.vsnd" );
		}

		GameObject.Destroy();
	}

	/// <summary>Every player sees the pieces fall for themselves; they are scenery from then on, not shared objects.</summary>
	[Rpc.Broadcast]
	static void Shatter( string file, Transform at, Vector3 from )
	{
		var mount = GameMount.Current;
		var scene = Game.ActiveScene;
		if ( mount is null || !scene.IsValid() || Application.IsDedicatedServer ) return;

		foreach ( var part in mount.BrokenParts( file ) )
		{
			var model = mount.LoadPart( file, part );
			if ( model is null || !model.IsValid() || model.IsError ) continue;

			bool stays = part.TrimStart( '$' ).StartsWith( "remain", StringComparison.OrdinalIgnoreCase );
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

			// Pieces are thrown away from where the blow landed, and stay where they come to rest.
			var centre = at.PointToWorld( model.Bounds.Center );
			var away = ( centre - from ).Normal + Vector3.Up * 0.4f + Vector3.Random * 0.3f;
			body.Velocity = away.Normal * Random.Shared.Float( 90f, 220f );
			body.AngularVelocity = Vector3.Random * 6f;
			Keep( go );
		}
	}
}
