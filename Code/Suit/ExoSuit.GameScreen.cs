using System;
using Sandbox;
using CrysisMount.Hud;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	/// <summary>
	/// Show the readout the installed game keeps in its own files, in place of this mount's own display.
	/// Off, or when the game's file can't be read, the mount's own display is drawn.
	/// </summary>
	[ConVar( "crysis_game_hud", Help = "Show the installed game's own readout while the suit is worn" )]
	public static bool UseGameScreen { get; set; } = true;

	/// <summary>Which frame of the game's mode icons goes with each of the suit's modes, in the order guard, dash, force, veil.</summary>
	public static int[] ModeFrames { get; set; } = { 3, 1, 2, 0 };

	const string ScreenFile = "libs/ui/hud_ammohealthenergysuit.gfx";

	MovieScreen _screen;
	RealTimeSince _screenTried = 100f;
	int _screenShows = int.MinValue;

	/// <summary>The game's readout, opened the first time it is wanted. Null when the game has none that can be read.</summary>
	public MovieScreen GameScreen
	{
		get
		{
			// Asked for again now and then while there is none: one that was open can be lost when the code is reloaded.
			if ( _screen is not null || _screenTried < 5f ) return _screen;
			_screenTried = 0f;
			_screen = MovieScreen.Open( ScreenFile );
			if ( _screen is null ) return null;

			// Parts the game brings up only now and then stay put away, and bars that would run by themselves are held.
			foreach ( var name in new[] { "RootWeaponSelect", "RootAmmoPickup", "PrimaryInfinityIcon", "SecondaryInfinityIcon", "OverheatBar", "OverheatBar2", "ReloadBar", "ReloadBar2" } )
				foreach ( var part in _screen.Root.FindAll( name ) ) part.Hidden = true;

			_screen.Root.Find( "GrenadeMode" )?.Clip?.GotoLabel( "empty", false );
			return _screen;
		}
	}

	/// <summary>Draw the game's own readout with the suit's numbers in it. False when there is none to draw.</summary>
	bool DrawGameScreen()
	{
		var screen = UseGameScreen ? GameScreen : null;
		var camera = Scene.Camera;
		bool shown = screen is not null && camera.IsValid();

		// While this readout is up, the game mode's own health and ammunition panels would only say the same twice.
		HideModePanels( shown );
		if ( !shown ) return false;

		// The weapon in hand is the one switched on under the wearer.
		BaseCombatWeapon weapon = null;
		if ( _player.IsValid() )
			foreach ( var held in _player.GameObject.Components.GetAll<BaseCombatWeapon>( FindMode.EnabledInSelfAndDescendants ) )
				if ( held.GameObject.Active ) { weapon = held; break; }
		bool armed = weapon.IsValid() && weapon.UsesAmmo;

		int health = Math.Clamp( (int)MathF.Ceiling( WearerHealth() * 100f ), 0, 100 );
		int energy = Math.Clamp( (int)MathF.Round( Energy / MaxEnergy * 100f ), 0, 100 );
		int inClip = armed ? ( weapon.UsesClips ? weapon.Clip1 : weapon.Ammo1 ) : -1;
		int inReserve = armed && weapon.UsesClips ? weapon.Ammo1 : -1;

		var (grenadeAmmo, grenadeCount) = GrenadeInHand;
		int shows = HashCode.Combine( health, energy, (int)Mode, inClip, inReserve, grenadeAmmo, grenadeCount );
		if ( shows != _screenShows )
		{
			_screenShows = shows;
			var root = screen.Root;

			root.Find( "HealthBar" )?.Clip?.Hold( health );
			root.Find( "EnergyBar" )?.Clip?.Hold( energy );
			Write( root, "HealthText", health.ToString() );
			Write( root, "EnergyText", energy.ToString() );
			root.Find( "SuitModeIcons" )?.Clip?.Hold( ModeFrames[Math.Clamp( (int)Mode, 0, 3 )] );

			var ammo = root.Find( "Ammo" );
			if ( ammo is not null ) ammo.Hidden = !armed;
			// The game writes its round count three figures wide, which is what its text box is laid out for.
			Write( root, "MagAmmo", inClip >= 0 ? inClip.ToString( "000" ) : "" );
			// A reserve without end is shown by the game's own sign for it rather than by a number.
			bool endless = inReserve > 99999;
			Write( root, "SecMagAmmo", inReserve >= 0 && !endless ? inReserve.ToString() : "" );
			// The game has one such sign beside the rounds loaded and one beside the reserve; the reserve is the endless one here.
			foreach ( var sign in root.FindAll( "SecondaryInfinityIcon" ) ) sign.Hidden = !endless;
			// The off hand's grenade: its kind by the game's own icon for it, and how many are left.
			root.Find( "GrenadeMode" )?.Clip?.GotoLabel( grenadeCount > 0 ? grenadeAmmo : "empty", false );
			Write( root, "GrenadeAmmo", grenadeCount > 0 ? grenadeCount.ToString() : "" );
			Write( root, "SecAmmo", "" );
			Write( root, "NumberText", "" );
			screen.Touch();
		}

		// The game lays its screens out on a stage 1024 wide and 768 high; this one sits in the stage's lower right corner.
		float scale = Screen.Height / 768f;
		var stage = new Rect( 800f, 560f, 250f, 180f );
		var onScreen = new Rect( Screen.Width - ( stage.Width + 6f ) * scale + _hudJolt.x, stage.Top * scale + _hudJolt.y, stage.Width * scale, stage.Height * scale );
		screen.Draw( camera.Hud, stage, onScreen, 1f - _hudTear * 0.6f );
		DrawRadar( camera );
		DrawGrenadeAlert( camera );
		DrawInteractIcon( camera );
		return true;
	}

	/// <summary>Panels of the game mode that this suit switched off, to be switched on again when the readout goes.</summary>
	readonly System.Collections.Generic.List<Component> _putAway = new();
	bool _panelsHidden;
	RealTimeSince _sincePanelLook = 100f;

	/// <summary>
	/// Switch the game mode's own health and ammunition panels off while the suit's readout stands in for
	/// them, and back on afterwards. The panels belong to the game mode, which this mount doesn't know by
	/// type, so they are found by name; only what was switched off here is switched on again.
	/// </summary>
	void HideModePanels( bool hide )
	{
		if ( IsProxy ) return;

		if ( !hide )
		{
			if ( !_panelsHidden ) return;
			_panelsHidden = false;
			foreach ( var panel in _putAway )
				if ( panel.IsValid() ) panel.Enabled = true;
			_putAway.Clear();
			return;
		}

		// Looked for again now and then: the game mode may bring its panels up after the suit is already on.
		if ( _panelsHidden && _sincePanelLook < 2f ) return;
		_panelsHidden = true;
		_sincePanelLook = 0f;

		foreach ( var panel in Scene.GetAllComponents<PanelComponent>() )
		{
			if ( !panel.Enabled || panel.GetType().Name != "Vitals" ) continue;
			panel.Enabled = false;
			_putAway.Add( panel );
		}

		// The game mode's own marks for where a hit came from: the game's readouts show that now.
		if ( _player.IsValid() )
			foreach ( var marks in _player.GameObject.Root.Components.GetAll<Component>( FindMode.EnabledInSelfAndDescendants ) )
			{
				if ( marks.GetType().Name != "PlayerDamageIndicators" ) continue;
				marks.Enabled = false;
				_putAway.Add( marks );
			}
	}

	Component _vitals;
	bool _vitalsSought;

	/// <summary>
	/// How much of the wearer's health is left, from none to all. The game mode keeps health on a component of
	/// its own that this mount doesn't know by type, so it is found by what it holds: a health and its most.
	/// </summary>
	float WearerHealth()
	{
		if ( !_player.IsValid() ) return 1f;

		if ( !_vitals.IsValid() && !_vitalsSought )
		{
			_vitalsSought = true;
			foreach ( var component in _player.GameObject.Components.GetAll<Component>( FindMode.EverythingInSelfAndAncestors ) )
			{
				var kind = TypeLibrary.GetType( component.GetType() );
				if ( kind?.GetProperty( "Health" ) is null || kind.GetProperty( "MaxHealth" ) is null ) continue;
				_vitals = component;
				break;
			}
		}

		if ( !_vitals.IsValid() ) return 1f;

		var type = TypeLibrary.GetType( _vitals.GetType() );
		float now = Convert.ToSingle( type.GetProperty( "Health" ).GetValue( _vitals ) ?? 100f );
		float most = Convert.ToSingle( type.GetProperty( "MaxHealth" ).GetValue( _vitals ) ?? 100f );
		return most > 0f ? Math.Clamp( now / most, 0f, 1f ) : 1f;
	}

	/// <summary>Put words into every text field of that name.</summary>
	static void Write( MovieClip root, string name, string words )
	{
		foreach ( var part in root.FindAll( name ) )
			if ( part.Clip is null ) part.Text = words;
	}
}
