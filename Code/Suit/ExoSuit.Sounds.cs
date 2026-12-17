using System;
using Sandbox;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	const string Bank = "interface/interface_combined/";

	SoundHandle _modeHum, _warning;
	string _humming = "", _warned = "";
	SuitMode _soundedMode = SuitMode.Guard;
	bool _soundStarted;

	/// <summary>
	/// The suit's sounds, all played out of the installed game's own sound files: a hum for the mode that is
	/// working, a sound as a mode is left, a push of effort on a strong jump, and a warning while energy or
	/// health runs low.
	/// </summary>
	void UpdateSounds( float speed )
	{
		if ( IsProxy || Application.IsDedicatedServer || GameMount.Current is null ) return;

		if ( !_soundStarted )
		{
			_soundStarted = true;
			_soundedMode = Mode;
		}

		// Leaving a mode has a sound of its own, apart from the one the new mode makes coming on.
		if ( Mode != _soundedMode )
		{
			string leaving = _soundedMode switch
			{
				SuitMode.Guard => "suit_armor_off",
				SuitMode.Veil => "suit_stealth_deselect",
				SuitMode.Dash => "servo_speed_stop_3rd_mono_2",
				_ => "",
			};
			if ( leaving.Length > 0 ) PlaySound( Bank + leaving, 0.6f );
			if ( _soundedMode == SuitMode.Veil ) PlayVoice( "suit_full_cloak_off" );
			_soundedMode = Mode;
		}

		// One hum at a time: armour while it has energy to stop a hit with, the veil while it is up, the legs while running fast.
		bool running = _player.IsValid() && _run > 0f && speed > _run * 1.05f;
		string hum = Energy <= 0f ? ""
			: Mode == SuitMode.Veil ? "suit_cloak_loop"
			: Mode == SuitMode.Dash && running ? "servo_speed_loop_01c"
			: Mode == SuitMode.Guard && _sinceHit < 2.5f ? "suit_armor_loop"
			: "";
		Keep( ref _modeHum, ref _humming, hum, 0.45f );

		if ( Mode == SuitMode.Force && Energy > 0f && _player.IsValid() && _player.IsOnGround && Input.Pressed( "Jump" ) )
			PlaySound( Bank + "suit_strength_use_051", 0.7f );

		string warning = WearerHealth() < 0.3f ? "health_low_loop" : Energy < 20f ? "energy_low_loop" : "";
		Keep( ref _warning, ref _warned, warning, 0.5f );
	}

	/// <summary>Keep one sound going for as long as it is wanted, and let it go when it isn't or another is.</summary>
	void Keep( ref SoundHandle handle, ref string playing, string wanted, float volume )
	{
		if ( wanted != playing )
		{
			if ( handle.IsValid() ) handle.Stop( 0.25f );
			handle = null;
			playing = wanted;
		}

		if ( wanted.Length == 0 ) return;

		// A sound that isn't marked to repeat in the game's file is started again as it ends.
		if ( handle.IsValid() && !handle.IsStopped && !handle.Finished ) return;

		var file = SoundFile.Load( GameMount.Current.AssetPath( $"sounds/{Bank}{wanted}.vsnd" ) );
		if ( !file.IsValid() ) return;

		handle = Sound.PlayFile( file, volume );
		if ( !handle.IsValid() ) return;
		handle.ListenLocal = true;
		handle.Position = Vector3.Forward * 10f;
	}

	void StopSounds()
	{
		if ( _modeHum.IsValid() ) _modeHum.Stop( 0.2f );
		if ( _warning.IsValid() ) _warning.Stop( 0.2f );
		_modeHum = null;
		_warning = null;
		_humming = "";
		_warned = "";
	}
}
