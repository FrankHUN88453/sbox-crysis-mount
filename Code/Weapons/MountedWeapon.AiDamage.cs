using System.Runtime.CompilerServices;
using Sandbox;

namespace CrysisMount.Weapons;

/// <summary>
/// A soldier's shot at the player does what the game's files say a soldier's shot does to the player
/// (ai_vs_player_damage, one whole shot, shared by a shotgun's pellets), not what the player's own shot does.
/// </summary>
public sealed partial class MountedWeapon : Component.IDamageable.IEvents
{
	/// <summary>What one shot does to the player when a soldier fires it; 0 leaves its hits as they are.</summary>
	[Property] public float AiDamage { get; set; }

	static readonly ConditionalWeakTable<DamageInfo, object> _settled = new();

	void Component.IDamageable.IEvents.OnDamaging( Component.IDamageable.DamageEvent e ) => SettleAiDamage( e );

	/// <summary>
	/// Puts a soldier's hit on the player at the game's value, once per hit, whichever listener hears it first
	/// (the suit must see the settled value before it takes its share).
	/// </summary>
	public static void SettleAiDamage( Component.IDamageable.DamageEvent e )
	{
		var info = e.DamageInfo;
		if ( info is null || e.Cancelled || _settled.TryGetValue( info, out _ ) ) return;
		_settled.Add( info, null );

		var weapon = info.Weapon.IsValid() ? info.Weapon.Components.Get<MountedWeapon>( FindMode.EverythingInSelfAndAncestors ) : null;
		if ( weapon is null || weapon.AiDamage <= 0f ) return;

		var shooter = info.Attacker;
		if ( !shooter.IsValid() || shooter.Components.Get<Sandbox.Npcs.BaseNpc>( FindMode.EverythingInSelfAndAncestors ) is null ) return;
		if ( !e.Victim.IsValid() || e.Victim.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors | FindMode.EverythingInDescendants ) is null ) return;

		e.AcceptedDamage = weapon.AiDamage / System.Math.Max( weapon.Ballistics.Pellets, 1 );

		// The game's soldiers do the same to the player wherever they hit; the player here takes twice from the head
		// after this, which that halves back.
		if ( info.Tags is not null && info.Tags.Has( "head" ) ) e.AcceptedDamage *= 0.5f;
	}
}
