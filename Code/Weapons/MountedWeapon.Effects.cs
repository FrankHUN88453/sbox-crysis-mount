using System;
using Sandbox;
using CrysisMount.Effects;

namespace CrysisMount.Weapons;

public sealed partial class MountedWeapon
{
	/// <summary>The game's effect for a shot leaving the barrel, and the bone it comes from.</summary>
	[Property] public string MuzzleEffect { get; set; } = "";
	[Property] public string MuzzleBone { get; set; } = "";

	/// <summary>The game's effect for the spent case, and the bone it is thrown from.</summary>
	[Property] public string ShellEffect { get; set; } = "";
	/// <summary>The game's name for the round it fires, which decides what a hit looks and sounds like.</summary>
	[Property] public string Ammo { get; set; } = "";
	[Property] public string ShellBone { get; set; } = "";

	/// <summary>How far the light of a shot reaches, in metres. Zero for none.</summary>
	[Property] public float FlashRadius { get; set; }

	/// <summary>Set for a launcher: what it fires flies and goes off instead of hitting at once.</summary>
	[Property] public string ProjectileModel { get; set; } = "";
	[Property] public float ProjectileSpeed { get; set; }
	[Property] public float ProjectileGravity { get; set; }
	[Property] public float ProjectileThrust { get; set; }
	[Property] public float ProjectileLife { get; set; } = 5f;
	[Property] public float BlastRadius { get; set; }
	[Property] public float BlastDamage { get; set; }
	[Property] public string TrailEffect { get; set; } = "";
	[Property] public string BlastEffect { get; set; } = "";
	[Property] public string BlastSound { get; set; } = "";

	public override void PrimaryAttack()
	{
		if ( Melee )
		{
			Punch();
			return;
		}

		if ( ProjectileSpeed <= 0f )
		{
			base.PrimaryAttack();
			return;
		}

		if ( Owner.IsValid() && !TakePrimaryAmmo( 1 ) )
		{
			DryFire();
			return;
		}

		TimeSinceShoot = 0;
		SetNextFire( PrimaryDelay );
		ShootEffects();

		var ray = AimRay;
		Launch( ray.Position + ray.Forward * 45f, ray.Forward );
	}

	[Rpc.Host]
	void Launch( Vector3 start, Vector3 direction )
	{
		if ( !Rpc.Caller.IsHost && Rpc.Caller != Network.Owner ) return;

		var go = new GameObject( true, "Rocket" );
		go.WorldPosition = start;
		go.WorldRotation = Rotation.LookAt( direction );
		go.Tags.Add( "effect" );

		if ( !string.IsNullOrEmpty( ProjectileModel ) )
		{
			var model = Model.Load( ProjectileModel );
			if ( model.IsValid() && !model.IsError ) go.AddComponent<ModelRenderer>().Model = model;
		}

		var rocket = go.AddComponent<MountedRocket>();
		rocket.Velocity = direction.Normal * ProjectileSpeed;
		rocket.Gravity = ProjectileGravity;
		rocket.Thrust = ProjectileThrust;
		rocket.Life = ProjectileLife;
		rocket.BlastRadius = BlastRadius;
		rocket.Damage = BlastDamage;
		rocket.TrailEffect = TrailEffect;
		rocket.BlastEffect = BlastEffect;
		rocket.BlastSound = BlastSound;
		rocket.Instigator = Owner.IsValid() ? Owner.GameObject : GameObject;
		go.NetworkSpawn();
	}

	GameObject _flashLight;
	RealTimeSince _sinceFlash;
	bool _effectsReady;

	void PrepareEffects()
	{
		if ( _effectsReady ) return;
		_effectsReady = true;

		EffectPlayer.Preload( MuzzleEffect );
		EffectPlayer.Preload( ShellEffect );
	}

	void PlayShotEffects()
	{
		var renderer = ViewModel.IsValid() ? ViewModel.Components.Get<SkinnedModelRenderer>( FindMode.EverythingInSelfAndDescendants ) : null;
		bool own = renderer.IsValid() && !IsProxy;

		// A silenced shot shows no flame.
		if ( !Quiet && !string.IsNullOrEmpty( MuzzleEffect ) )
		{
			var at = Place( renderer, own, MuzzleBone, "weapon_term" );
			EffectPlayer.Play( MuzzleEffect, at.Position, at.Rotation, own ? ViewModel : GameObject, own, 1.5f );
			Flash( at.Position );
		}

		if ( !string.IsNullOrEmpty( ShellEffect ) )
		{
			var at = Place( renderer, own, ShellBone, "weapon_term" );
			EffectPlayer.Play( ShellEffect, at.Position, at.Rotation, null, false, 2.5f );
		}
	}

	/// <summary>
	/// What this engine calls a kind of surface, and the game's word for the nearest thing it has an effect for.
	/// </summary>
	static readonly (string Surface, string Effect)[] Impacts =
	{
		("flesh", "flesh"), ("blood", "flesh"), ("metal", "metal"), ("chain", "metal"), ("wood", "wood"),
		("glass", "glass"), ("grass", "grass"), ("sand", "sand"), ("snow", "snow"), ("mud", "mud"),
		("dirt", "soil"), ("soil", "soil"), ("gravel", "pebble"), ("rock", "rock"), ("stone", "rock"),
		("plastic", "plastic"), ("rubber", "rubber"), ("water", "water"), ("cloth", "fabric"), ("carpet", "fabric"),
		("paper", "paper"), ("cardboard", "paper"), ("leaf", "leaf"), ("foliage", "leaf"), ("concrete", "concrete"),
		("brick", "concrete"), ("tile", "concrete"), ("plaster", "concrete"),
	};

	RealTimeSince _sinceImpact;

	void PlayImpact( in ShotEffect shot )
	{
		// A shotgun's pellets land together; one puff per moment is plenty.
		if ( _sinceImpact < 0.03f ) return;

		// A round that crosses the sea's surface on its way splashes there: the water itself is not solid to a trace.
		if ( SplashOnWater( shot ) ) { _sinceImpact = 0; return; }
		if ( !shot.Hit ) return;
		_sinceImpact = 0;

		string surface = shot.Surface?.ResourceName?.ToLowerInvariant() ?? "";
		// What the game's own table of hits says for this round on this surface.
		if ( Effects.MaterialEffects.PlayHit( string.IsNullOrEmpty( Ammo ) ? "bullet" : Ammo, surface, shot.HitPosition, shot.Normal, shot.HitObject ) ) return;

		string kind = "default";
		foreach ( var (name, effect) in Impacts )
		{
			if ( !surface.Contains( name ) ) continue;
			kind = effect;
			break;
		}

		string found = kind == "paper" ? "bullet.hit_paper.cardboard" : $"bullet.hit_{kind}.a";
		var away = Rotation.LookAt( shot.Normal );
		if ( EffectPlayer.Play( found, shot.HitPosition + shot.Normal, away, null, false, 3f ) is null && kind != "default" )
			EffectPlayer.Play( "bullet.hit_default.a", shot.HitPosition + shot.Normal, away, null, false, 3f );
	}

	/// <summary>
	/// Where the shot's line first goes down through a water surface, the game's water hit is played there,
	/// as its own table of hits says for this round. True when it did.
	/// </summary>
	bool SplashOnWater( in ShotEffect shot )
	{
		var from = Owner.IsValid() ? Owner.EyePosition : shot.Origin ?? WorldPosition;
		var to = shot.HitPosition;
		if ( !shot.Hit && Owner.IsValid() ) to = from + Owner.EyeAngles.Forward * 40000f;

		foreach ( var water in Scene.GetAllComponents<WaterBody>() )
		{
			float level = water.WorldPosition.z;
			if ( from.z <= level || to.z >= level ) continue;

			var at = Vector3.Lerp( from, to, ( from.z - level ) / ( from.z - to.z ) );
			if ( !water.Ocean )
			{
				var local = water.WorldTransform.PointToLocal( at );
				if ( MathF.Abs( local.x ) > water.Size.x * 0.5f || MathF.Abs( local.y ) > water.Size.y * 0.5f ) continue;
			}

			if ( !Effects.MaterialEffects.PlayHit( string.IsNullOrEmpty( Ammo ) ? "bullet" : Ammo, "mat_water", at, Vector3.Up, null ) )
				EffectPlayer.Play( "bullet.hit_water.a", at, Rotation.LookAt( Vector3.Up ), null, false, 3f );
			return true;
		}

		return false;
	}

	/// <summary>Where on the weapon an effect starts: the named bone of the view model, or the weapon in the hand.</summary>
	Transform Place( SkinnedModelRenderer renderer, bool own, string bone, string fallback )
	{
		if ( own )
		{
			if ( !string.IsNullOrEmpty( bone ) && renderer.TryGetBoneTransform( bone, out var found ) ) return found;
			if ( renderer.TryGetBoneTransform( fallback, out var end ) ) return end;
		}

		if ( Owner.IsValid() )
		{
			var eyes = Owner.EyeAngles.ToRotation();
			return new Transform( Owner.EyePosition + eyes.Forward * 30f + eyes.Right * 8f + eyes.Down * 8f, eyes );
		}

		return new Transform( WorldPosition, WorldRotation );
	}

	void Flash( Vector3 position )
	{
		if ( FlashRadius <= 0f ) return;

		if ( !_flashLight.IsValid() )
		{
			_flashLight = new GameObject( true, "Shot light" );
			_flashLight.NetworkMode = NetworkMode.Never;
			_flashLight.Flags |= GameObjectFlags.NotSaved;

			var light = _flashLight.AddComponent<PointLight>();
			light.LightColor = new Color( 1f, 0.85f, 0.6f ) * 3f;
			light.Radius = FlashRadius * 39.37f * 2f;
			light.Shadows = false;
		}

		_flashLight.WorldPosition = position;
		_flashLight.Enabled = true;
		_sinceFlash = 0;
	}

	void UpdateEffects()
	{
		PrepareEffects();
		if ( _flashLight.IsValid() && _flashLight.Enabled && _sinceFlash > 0.05f ) _flashLight.Enabled = false;
	}

	void ClearEffects()
	{
		if ( _flashLight.IsValid() ) _flashLight.Destroy();
		_flashLight = null;
	}
}
