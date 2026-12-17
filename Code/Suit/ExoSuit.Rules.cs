using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Sandbox;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	/// <summary>
	/// The suit's settings as the installed game keeps them in its own settings files: the shared ones in
	/// Engine/Config/common.cfg, then those of the normal difficulty in Game/Config/diff_normal.cfg over them.
	/// Read once; empty when the game has none.
	/// </summary>
	static Dictionary<string, float> _gameSettings;

	static Dictionary<string, float> GameSettings
	{
		get
		{
			if ( _gameSettings is not null ) return _gameSettings;

			var mount = GameMount.Current;
			if ( mount is null ) return new();

			_gameSettings = new( StringComparer.OrdinalIgnoreCase );
			foreach ( var file in new[] { "Engine/Config/common.cfg", "Game/Config/diff_normal.cfg" } )
			{
				var text = mount.ReadLooseText( file );
				if ( text is null ) continue;
				foreach ( Match m in Regex.Matches( text, @"^\s*(\w+)\s*=\s*(-?[\d.]+)", RegexOptions.Multiline ) )
					if ( float.TryParse( m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value ) )
						_gameSettings[m.Groups[1].Value] = value;
			}

			return _gameSettings;
		}
	}

	static float GameSetting( string name, float otherwise ) => GameSettings.TryGetValue( name, out var value ) ? value : otherwise;

	/// <summary>The game counts its suit energy to 200; this suit counts to <see cref="MaxEnergy"/>.</summary>
	const float GameEnergy = 200f;

	/// <summary>
	/// Take on the game's own timings: how long before energy comes back after it is spent and how long a full
	/// refill takes, how long before health comes back after a hit and how long a full heal takes, and what a hit
	/// costs while cloaked.
	/// </summary>
	void TakeGameSettings()
	{
		RechargeDelay = GameSetting( "g_playerSuitEnergyRechargeDelay", RechargeDelay );

		float refill = GameSetting( "g_playerSuitEnergyRechargeTime", 0f );
		if ( refill > 0f ) RechargeRate = MaxEnergy / refill;

		HealDelay = GameSetting( "g_playerSuitHealthRegenDelay", HealDelay );
		HealTime = GameSetting( "g_playerSuitHealthRegenTime", HealTime );
		VeilHitCost = GameSetting( "g_suitCloakEnergyDrainWhenDamaged", VeilHitCost * GameEnergy / MaxEnergy ) * MaxEnergy / GameEnergy;
	}

	/// <summary>Seconds without being hurt before the suit starts healing its wearer.</summary>
	[Property] public float HealDelay { get; set; } = 5f;

	/// <summary>Seconds the suit takes to heal its wearer from nothing to full.</summary>
	[Property] public float HealTime { get; set; } = 6f;

	/// <summary>Energy a hit takes while the veil is up, on top of whatever it soaks up.</summary>
	[Property] public float VeilHitCost { get; set; } = 16.5f;

	RealTimeSince _sinceHurt = 100f;
	bool _healing;

	/// <summary>Heal the wearer back up once they have gone a while unhurt, as the game's suit does.</summary>
	void Heal()
	{
		if ( _sinceHurt < HealDelay || HealTime <= 0f || !_player.IsValid() ) { _healing = false; return; }

		WearerHealth();
		if ( !_vitals.IsValid() ) return;

		var type = TypeLibrary.GetType( _vitals.GetType() );
		var health = type?.GetProperty( "Health" );
		var most = type?.GetProperty( "MaxHealth" );
		if ( health is null || most is null || !health.CanWrite ) return;

		float now = Convert.ToSingle( health.GetValue( _vitals ) ?? 0f );
		float full = Convert.ToSingle( most.GetValue( _vitals ) ?? 0f );
		if ( now <= 0f || now >= full ) { _healing = false; return; }

		// The game's own sound as health starts coming back.
		if ( !_healing ) PlaySound( "interface/interface_combined/health_restoring", 0.6f );
		_healing = true;

		float next = MathF.Min( full, now + full / HealTime * Time.Delta );
		health.SetValue( _vitals, Convert.ChangeType( next, health.PropertyType ) );
	}
}
