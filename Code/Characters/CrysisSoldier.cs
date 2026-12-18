using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Npcs;

namespace CrysisMount.Characters;

/// <summary>
/// A soldier of the installed game on this engine's fighting NPC: it keeps watch, hunts what it hears,
/// takes cover behind distance and shoots with its own weapon. A friendly one follows the player who presses it.
/// </summary>
[Title( "Crysis Soldier" ), Category( "Crysis Mount" ), Icon( "military_tech" )]
public sealed class CrysisSoldier : BaseCombatNpc, Component.IPressable
{
	/// <summary>Other looks of the same soldier: one is picked when it appears.</summary>
	[Property] public List<Model> Variants { get; set; } = new();

	/// <summary>On the player's side: fights the other side and follows whoever presses it.</summary>
	[Property, Title( "Friendly" )]
	public bool Friendly
	{
		get => Faction == Factions.Ally;
		set
		{
			if ( value == Friendly ) return;
			Faction = value ? Factions.Ally : Factions.Enemy;
			if ( !value ) Leader = null;
		}
	}

	protected override void OnAwake()
	{
		if ( Variants.Count > 0 && Renderer.IsValid() && !IsProxy )
		{
			var pick = Variants[Random.Shared.Next( Variants.Count )];
			if ( pick.IsValid() && !pick.IsError ) Renderer.Model = pick;
		}

		base.OnAwake();
	}

	protected override void OnDamaged( IDamageable.DamageEvent damage )
	{
		base.OnDamaged( damage );
		GetComponent<CharacterAnimator>()?.PlayOnce( "flinch", 0.45f );
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		// Someone on the other side is taken by the throat, by a wearer of the suit: the suit shows the game's own grab
		// sign under the crosshair for it (ExoSuit.Interact).
		if ( !Friendly ) return null;
		return Leader.IsValid()
			? new IPressable.Tooltip( "Stop following", "person_off", null )
			: new IPressable.Tooltip( "Follow me", "follow_the_signs", null );
	}

	bool IPressable.CanPress( IPressable.Event e ) => Friendly || Suit.ExoSuit.Of( e.Source?.GameObject )?.CanGrab( this ) == true;

	bool IPressable.Press( IPressable.Event e )
	{
		if ( !Friendly ) return Suit.ExoSuit.Of( e.Source?.GameObject )?.Grab( this ) == true;
		ToggleFollow( e.Source.GameObject );
		return true;
	}

	[Rpc.Host]
	void ToggleFollow( GameObject presser )
	{
		if ( !Friendly || !presser.IsValid() ) return;
		var player = presser.Root.GetComponent<PlayerController>();
		if ( !player.IsValid() ) return;
		if ( Rpc.Caller is not null && player.Network.Owner != Rpc.Caller ) return;
		Leader = Leader == player.GameObject ? null : player.GameObject;
	}
}
