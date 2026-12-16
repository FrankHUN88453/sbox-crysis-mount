using System;
using System.Collections.Generic;
using Sandbox;

namespace CrysisMount.Weapons;

/// <summary>
/// A firearm whose numbers, models and sounds all come from the mounted game. The game's own
/// animations aren't read, so the view model is moved by code: sway, a kick on each shot and a dip while reloading.
/// </summary>
[Title( "Mounted Weapon" ), Category( "Crysis Mount" ), Icon( "sports_martial_arts" )]
public sealed partial class MountedWeapon : BaseCombatWeapon
{
	[Property] public List<string> FireSounds { get; set; } = new();
	[Property] public List<string> ReloadSounds { get; set; } = new();
	[Property] public string DrySound { get; set; }

	/// <summary>
	/// Where the gun's grip sits relative to the eye: forward, left, up.
	/// </summary>
	[Property] public Vector3 ViewOffset { get; set; } = new( 20f, -7f, -8.5f );

	/// <summary>
	/// How hard a shot throws the view up, in degrees.
	/// </summary>
	[Property] public float Kick { get; set; } = 0.6f;

	float _kick;
	float _reloadDip;
	Angles _sway;
	Rotation _lastView = Rotation.Identity;
	RealTimeSince _lastDry;
	readonly List<(float Time, string Sound)> _queued = new();
	RealTimeSince _sinceReload;

	protected override void OnShootEffects( ShotEffect shot )
	{
		base.OnShootEffects( shot );
		if ( shot.NoEvents ) return;

		Play( Pick( Quiet && QuietFireSounds.Count > 0 ? QuietFireSounds : FireSounds ), Quiet ? 0.7f : 1f, Random.Shared.Float( 0.97f, 1.03f ) );
		_kick = 1f;
		var firing = Animator;
		string aimed = _aiming && firing.IsValid() ? firing.FindWith( "fire", AimKind ) ?? firing.FindWith( "fire", "ironsight" ) : null;
		if ( aimed is not null ) firing.PlayNamed( 1f, aimed );
		else firing?.Play( 1f, "fire_bullets", "fire" );
		PlayShotEffects();
		PlayImpact( shot );

		// A suit in force mode steadies the weapon, and a veiled one gives itself away by firing.
		var suit = Owner.IsValid() ? Suit.ExoSuit.Of( Owner.GameObject ) : null;
		float kick = Kick * ( suit?.RecoilScale ?? 1f );
		if ( !IsProxy ) suit?.OnWeaponFired();
		if ( Owner.IsValid() && !IsProxy )
		{
			var angles = Owner.EyeAngles;
			angles.pitch -= kick;
			angles.yaw += Random.Shared.Float( -kick, kick ) * 0.4f;
			Owner.EyeAngles = angles;
		}
	}

	protected override void OnDestroy()
	{
		ClearFitted();
		ClearEffects();
		base.OnDestroy();
	}

	// A weapon held up for fitting can't be fired.
	public override bool CanPrimaryAttack() => !_fitting && base.CanPrimaryAttack();

	public override void DryFire()
	{
		base.DryFire();
		if ( _lastDry < 0.25f ) return;
		_lastDry = 0;
		Play( DrySound, 0.8f, 1f );
	}

	protected override void OnReloadStarted()
	{
		base.OnReloadStarted();

		// The game plays these one after another from its reload animation; spread them over the reload instead.
		_queued.Clear();
		_sinceReload = 0;
		Animator?.Play( 1f, ReloadTime, "reload_chamber_full", "reload" );
		int count = ReloadSounds.Count;
		for ( int i = 0; i < count; i++ )
			_queued.Add( (ReloadTime * 0.9f * i / Math.Max( 1, count ), ReloadSounds[i]) );
	}

	protected override void OnReloadCancelled()
	{
		base.OnReloadCancelled();
		_queued.Clear();
	}

	protected override void OnHolstered()
	{
		base.OnHolstered();
		_queued.Clear();
		ClearFitted();
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		// The model that lies in the world is only for a weapon nobody carries; a held one shows its view or hand model.
		bool carried = Inventory.IsValid();
		foreach ( var child in GameObject.Children )
			if ( child.Name == "Pickup model" && child.Enabled == carried ) child.Enabled = !carried;

		UpdateFitting();
		UpdateMelee();
		UpdateEffects();

		while ( _queued.Count > 0 && _sinceReload >= _queued[0].Time )
		{
			Play( _queued[0].Sound, 0.9f, 1f );
			_queued.RemoveAt( 0 );
		}

		_kick = _kick.LerpTo( 0f, Time.Delta * 12f );
		_reloadDip = _reloadDip.LerpTo( IsReloading ? 1f : 0f, Time.Delta * 8f );
	}

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		if ( !ViewModel.IsValid() ) return;

		// Let the gun trail a little behind the view as it turns.
		var turn = ( _lastView.Inverse * view.Rotation ).Angles();
		_lastView = view.Rotation;
		_sway.pitch = Math.Clamp( _sway.pitch + turn.pitch * 0.35f, -4f, 4f );
		_sway.yaw = Math.Clamp( _sway.yaw + turn.yaw * 0.35f, -4f, 4f );
		_sway = Angles.Lerp( _sway, Angles.Zero, Math.Min( 1f, Time.Delta * 9f ) );

		float speed = Owner.IsValid() ? Owner.Velocity.WithZ( 0 ).Length : 0f;
		float bob = MathF.Sin( Time.Now * 9f ) * Math.Min( speed / 300f, 1f ) * 0.35f;

		Vector3 offset;
		Rotation rotation;
		if ( Animator.IsValid() )
		{
			// The game's animations are made around the eye and carry their own kick and reload: only sway is added.
			offset = new Vector3( 0f, 0f, bob * 0.5f );
			rotation = view.Rotation * Rotation.From( -_sway.pitch * 0.6f, -_sway.yaw * 0.6f, 0f );
		}
		else
		{
			offset = ViewOffset + new Vector3( -_kick * 1.6f, 0f, bob - _reloadDip * 5f );
			rotation = view.Rotation * Rotation.From( -_sway.pitch - _kick * 2.5f + _reloadDip * 18f, -_sway.yaw, _reloadDip * -12f );
		}

		// Looking down the sights narrows the view, more so through a scope.
		if ( _aim < 0.01f || _baseFieldOfView <= 0f ) _baseFieldOfView = camera.FieldOfView;
		if ( _aim >= 0.01f ) camera.FieldOfView = _baseFieldOfView / ( 1f + ( SightZoom - 1f ) * _aim );

		ViewModel.WorldPosition = view.Position + view.Rotation * offset;
		ViewModel.WorldRotation = rotation;
	}

	/// <summary>The view model's animator, when the model came with the game's animations.</summary>
	WeaponAnimator Animator => ViewModel.IsValid() ? ViewModel.Components.Get<WeaponAnimator>( FindMode.EverythingInSelfAndDescendants ) : null;

	string Pick( List<string> sounds ) => sounds is { Count: > 0 } ? sounds[Random.Shared.Next( sounds.Count )] : null;

	void Play( string path, float volume, float pitch )
	{
		if ( string.IsNullOrEmpty( path ) || Application.IsDedicatedServer ) return;

		var file = SoundFile.Load( path );
		if ( !file.IsValid() ) return;

		var handle = Sound.PlayFile( file, volume, pitch );
		if ( !handle.IsValid() ) return;

		// Your own gun shouldn't pan around your head, everyone else's comes from where they stand.
		if ( Owner.IsValid() && !IsProxy )
		{
			handle.ListenLocal = true;
			handle.Position = Vector3.Forward * 20f;
		}
		else
		{
			handle.Position = WorldPosition;
		}
	}
}
