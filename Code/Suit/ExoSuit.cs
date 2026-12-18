using System;
using System.Linq;
using Sandbox;

namespace CrysisMount.Suit;

/// <summary>
/// What the suit is currently spending its energy on.
/// </summary>
public enum SuitMode
{
	/// <summary>Energy soaks up damage before health does.</summary>
	Guard,
	/// <summary>Faster on foot, paid for while moving.</summary>
	Dash,
	/// <summary>Higher jumps and a steadier aim.</summary>
	Force,
	/// <summary>Nearly invisible, paid for by the second and broken by firing.</summary>
	Veil
}

/// <summary>
/// An energy driven exo suit for a player: one pool of energy, four modes that spend it differently.
/// Its sounds are played out of the mounted game's files; the rules and the display are this mount's own.
/// </summary>
[Title( "Exo Suit" ), Category( "Crysis Mount" ), Icon( "shield" )]
public sealed partial class ExoSuit : Component, Component.IDamageable.IEvents
{
	public const float MaxEnergy = 100f;

	[Property, Sync] public SuitMode Mode { get; set; } = SuitMode.Guard;
	[Property, Sync] public float Energy { get; set; } = MaxEnergy;

	/// <summary>
	/// Seconds without spending before energy starts coming back.
	/// </summary>
	[Property] public float RechargeDelay { get; set; } = 1.6f;

	/// <summary>
	/// Energy regained per second once recharging.
	/// </summary>
	[Property] public float RechargeRate { get; set; } = 22f;

	/// <summary>
	/// How much of a weapon's kick gets through to the view.
	/// </summary>
	public float RecoilScale => Mode == SuitMode.Force && Energy > 1f ? 0.35f : 1f;

	public bool IsVeiled => Mode == SuitMode.Veil && Energy > 0f;

	PlayerController _player;
	float _walk, _run, _jump;
	bool _speedsStored;
	RealTimeSince _sinceSpent = 10f;
	RealTimeSince _sinceSwitch = 10f;
	RealTimeSince _sinceHit = 10f;
	bool _wasVeiled;
	bool _recharging;
	bool _lowWarned;

	public static ExoSuit Of( GameObject holder )
	{
		return holder.IsValid() ? holder.Components.Get<ExoSuit>( FindMode.EverythingInSelfAndAncestors ) : null;
	}

	/// <summary>
	/// Put a suit on whoever this client is playing. Returns it, or null when there is nobody to wear it.
	/// </summary>
	public static ExoSuit Equip( GameObject player )
	{
		if ( !player.IsValid() ) return null;
		return player.Components.Get<ExoSuit>() ?? player.Components.Create<ExoSuit>();
	}

	[ConCmd( "exosuit", Help = "Put the exo suit on your player (Crysis mount)." )]
	public static void EquipCommand()
	{
		var player = Game.ActiveScene?.GetAllComponents<PlayerController>().FirstOrDefault( x => !x.IsProxy );
		if ( !player.IsValid() )
		{
			Log.Warning( "exosuit: no player to put the suit on." );
			return;
		}

		Equip( player.GameObject );
		Log.Info( "Exo suit on. H switches mode." );
	}

	protected override void OnStart()
	{
		_player = Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors );
		TakeGameSettings();
		_sinceSwitch = 0f;

		// Putting the suit on starts it up as the game does: its readout runs, and it names the mode it starts in.
		if ( !IsProxy )
		{
			PlaySound( "interface/interface_combined/hud_activate_01", 0.8f );
			PlayModeChange( Mode );
		}
	}

	protected override void OnDisabled()
	{
		if ( _held is not null ) LetGo( Vector3.Zero, false );
		if ( _carried is not null ) PutDown( Vector3.Zero );
		RemoveGrabHand();
		RestoreSpeeds();
		SetVeilLook( false );
		StopSounds();
		HideModePanels( false );
		CloseQuickMenu( false );
		ClearModeEffects();
		ClearRadar();
		RestoreBody();
	}

	/// <summary>
	/// Switch to a mode. The suit falls back to guard on its own when a mode runs it dry.
	/// </summary>
	public void SetMode( SuitMode mode )
	{
		if ( Mode == mode ) return;

		Mode = mode;
		_sinceSwitch = 0f;

		PlaySound( mode switch
		{
			SuitMode.Guard => "interface/interface_combined/armor_activate",
			SuitMode.Dash => "interface/interface_combined/suit_speed_activate_07_good",
			SuitMode.Force => "interface/interface_combined/suit_strength_activate_04",
			_ => "interface/interface_combined/cloak_activate",
		}, 0.9f );

		if ( !IsProxy ) PlayModeChange( mode );
	}

	/// <summary>
	/// Take energy out of the pool. Returns how much was actually there to take.
	/// </summary>
	public float Spend( float amount )
	{
		if ( amount <= 0f ) return 0f;

		float taken = MathF.Min( amount, Energy );
		Energy -= taken;
		_sinceSpent = 0f;
		return taken;
	}

	/// <summary>
	/// A held weapon went off: there is no staying hidden through that.
	/// </summary>
	public void OnWeaponFired()
	{
		if ( IsProxy || !IsVeiled ) return;

		Spend( 45f );
		PlaySound( "interface/interface_combined/shoot_from_cloaked_fp", 0.8f );
	}

	protected override void OnUpdate()
	{
		if ( !_player.IsValid() ) _player = Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors );
		UpdateBody();

		if ( IsVeiled != _wasVeiled )
		{
			_wasVeiled = IsVeiled;
			_veiledAt = 0;
			SetVeilLook( _wasVeiled );
		}
		if ( _wasVeiled ) CloakLook.Feed( _veiledAt );

		if ( IsProxy ) return;

		if ( Input.Keyboard.Pressed( "h" ) && !_menuOpen )
			SetMode( (SuitMode)(((int)Mode + 1) % 4) );

		Simulate();
		Heal();
		DrawModeEffects();
		DrawHitEdges();
		if ( !DrawGameScreen() ) DrawDisplay();
		UpdateQuickMenu();
		UpdateGrenades();
		UpdateGrab();
		UpdateCarry();
	}

	void Simulate()
	{
		float speed = _player.IsValid() ? _player.Velocity.WithZ( 0f ).Length : 0f;
		UpdateSounds( speed );

		if ( _player.IsValid() )
		{
			if ( !_speedsStored )
			{
				_walk = _player.WalkSpeed;
				_run = _player.RunSpeed;
				_jump = _player.JumpSpeed;
				_speedsStored = true;
			}

			bool dash = Mode == SuitMode.Dash && Energy > 0f;
			bool force = Mode == SuitMode.Force && Energy > 0f;

			_player.WalkSpeed = _walk * (dash ? 1.35f : 1f);
			_player.RunSpeed = _run * (dash ? 1.75f : 1f);
			_player.JumpSpeed = _jump * (force ? 1.7f : 1f);

			if ( dash && speed > _run * 1.05f ) Spend( 14f * Time.Delta );
			if ( force && _player.IsOnGround && Input.Pressed( "Jump" ) ) Spend( 18f );
		}

		if ( Mode == SuitMode.Veil && Energy > 0f )
		{
			// Standing still costs little, running costs a lot.
			float moving = _run > 0f ? Math.Clamp( speed / _run, 0f, 1.5f ) : 0f;
			Spend( (3.5f + moving * 11f) * Time.Delta );
		}

		if ( Energy <= 0f && Mode != SuitMode.Guard )
		{
			PlaySound( "interface/interface_combined/energy_off", 0.9f );
			Mode = SuitMode.Guard;
			_sinceSwitch = 0f;
			PlayModeChange( Mode );
		}

		bool recharging = _sinceSpent > RechargeDelay && Energy < MaxEnergy;
		if ( recharging && !_recharging ) PlaySound( "interface/interface_combined/energy_restoring", 0.6f );
		_recharging = recharging;
		if ( recharging )
			Energy = MathF.Min( MaxEnergy, Energy + RechargeRate * Time.Delta );

		bool low = Energy < 20f;
		if ( low && !_lowWarned ) PlayLowEnergy();
		_lowWarned = low;
	}

	void RestoreSpeeds()
	{
		if ( !_speedsStored || !_player.IsValid() ) return;

		_player.WalkSpeed = _walk;
		_player.RunSpeed = _run;
		_player.JumpSpeed = _jump;
		_speedsStored = false;
	}

	TimeSince _veiledAt;

	/// <summary>The wearer and everything on them drawn with the game's cloak, or given back their own look.</summary>
	void SetVeilLook( bool veiled )
	{
		var wearer = _player.IsValid() ? _player.GameObject : GameObject;
		CloakLook.Set( wearer, veiled );
		VeilLegs( veiled );
		if ( veiled ) CloakLook.Feed( 0f );
	}

	void IDamageable.IEvents.OnDamaging( IDamageable.DamageEvent e )
	{
		if ( e.Victim != GameObject && !( e.Victim.IsValid() && e.Victim.IsDescendant( GameObject ) ) ) return;
		Weapons.MountedWeapon.SettleAiDamage( e );
		if ( e.Cancelled || e.AcceptedDamage <= 0f ) return;
		var hit = e.DamageInfo;
		Hurt( hit is null ? Vector3.Zero : hit.Origin != Vector3.Zero ? hit.Origin : hit.Position );

		// Guard stops everything it has energy for; the other modes only take the edge off.
		float share = Mode == SuitMode.Guard ? 1f : 0.3f;
		float absorbed = MathF.Min( e.AcceptedDamage * share, Energy );
		if ( absorbed <= 0f ) return;

		e.AcceptedDamage -= absorbed;
		TakeHit( absorbed );
	}

	/// <summary>The wearer was hurt: healing waits, and the veil pays for being hit, as the game's settings say.</summary>
	[Rpc.Owner]
	void Hurt( Vector3 from )
	{
		_sinceHurt = 0f;
		ShowHitFrom( from );
		if ( !IsVeiled ) return;
		Spend( VeilHitCost );
		PlaySound( "interface/interface_combined/hud_cloak_feedback", 0.8f );
	}

	[Rpc.Owner]
	void TakeHit( float absorbed )
	{
		Spend( absorbed );
		_sinceHit = 0f;
		// The game plays its armour hit only while the armour mode soaks it up.
		if ( Mode == SuitMode.Guard ) PlayArmourHit();
		PlaySound( $"interface/interface_combined/suit_bullet_impact_0{Random.Shared.Next( 1, 4 )}", 0.8f );
	}

	void PlaySound( string sample, float volume )
	{
		if ( IsProxy || Application.IsDedicatedServer || GameMount.Current is null ) return;

		var file = SoundFile.Load( GameMount.Current.AssetPath( $"sounds/{sample}.vsnd" ) );
		if ( !file.IsValid() ) return;

		var handle = Sound.PlayFile( file, volume );
		if ( !handle.IsValid() ) return;

		handle.ListenLocal = true;
		handle.Position = Vector3.Forward * 10f;
	}
}
