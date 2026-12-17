using System;
using Sandbox;
using Sandbox.Npcs;
using Sandbox.Npcs.Schedules;
using Sandbox.Npcs.Tasks;

namespace CrysisMount.Characters;

/// <summary>
/// Something that goes about its own business and runs from danger: the game's animals, and people who
/// aren't fighting. It wanders, and flees from anyone close, from gunfire and from being hurt.
/// </summary>
[Title( "Crysis Creature" ), Category( "Crysis Mount" ), Icon( "pets" )]
public sealed class CrysisCreature : BaseNpc
{
	/// <summary>How close a person may come before it runs.</summary>
	[Property] public float FleeRange { get; set; } = 250f;

	/// <summary>How far it strays while nothing bothers it.</summary>
	[Property] public float WanderRadius { get; set; } = 350f;

	/// <summary>Whether people scare it: animals are shy, a bystander only fears those with guns drawn.</summary>
	[Property] public bool Shy { get; set; } = true;

	GameObject _scare;
	TimeUntil _calm;

	public override string Faction => Factions.Citizen;

	protected override void SetupRelationships()
	{
		SetRelationship( Factions.Enemy, Disposition.Fearful );
		SetRelationship( Factions.Monster, Disposition.Fearful );
		if ( Shy )
		{
			SetRelationship( Factions.Player, Disposition.Fearful );
			SetRelationship( Factions.Ally, Disposition.Fearful );
		}
	}

	protected override void OnDamaged( IDamageable.DamageEvent damage )
	{
		base.OnDamaged( damage );
		if ( damage.Instigator.IsValid() )
		{
			Startle( damage.Instigator );
			// Run at once, rather than when what it was doing ends.
			EndCurrentSchedule();
		}
	}

	void Startle( GameObject from )
	{
		_scare = from;
		_calm = 6f;
	}

	protected override BaseSchedule SelectSchedule()
	{
		if ( Senses.IsValid() )
		{
			var threat = Senses.FindNearestVisible( Disposition.Fearful );
			if ( threat.IsValid() && threat.WorldPosition.Distance( WorldPosition ) < FleeRange ) Startle( threat );
			else if ( Senses.Disturbance is { Source: { } source } heard && source.IsValid() && heard.Position.Distance( WorldPosition ) < FleeRange * 3f ) Startle( source );
		}

		if ( _scare.IsValid() && !_calm )
		{
			var flee = GetSchedule<FleeSchedule>();
			flee.Source = _scare;
			flee.PanicLevel = 1f;
			return flee;
		}

		_scare = null;
		var wander = GetSchedule<WanderSchedule>();
		wander.Radius = WanderRadius;
		return wander;
	}
}

/// <summary>
/// The shark: it circles in the sea, and goes for anyone it sees in the water, biting when it reaches them.
/// </summary>
[Title( "Crysis Shark" ), Category( "Crysis Mount" ), Icon( "phishing" )]
public sealed class CrysisShark : BaseNpc
{
	[Property] public float BiteDamage { get; set; } = 60f;
	[Property] public float BiteReach { get; set; } = 80f;
	[Property] public float WanderRadius { get; set; } = 1500f;

	public override string Faction => Factions.Monster;

	protected override void SetupRelationships()
	{
		SetRelationship( Factions.Player, Disposition.Hostile );
		SetRelationship( Factions.Ally, Disposition.Hostile );
		SetRelationship( Factions.Enemy, Disposition.Hostile );
		SetRelationship( Factions.Citizen, Disposition.Hostile );
	}

	protected override BaseSchedule SelectSchedule()
	{
		var target = Senses.IsValid() ? Senses.FindBestTarget() : null;
		if ( target.IsValid() && Movement?.ProjectPoint( target.WorldPosition ) is not null )
		{
			var hunt = GetSchedule<HuntSchedule>();
			hunt.Target = target;
			return hunt;
		}

		var wander = GetSchedule<WanderSchedule>();
		wander.Radius = WanderRadius;
		return wander;
	}

	/// <summary>Swim at it fast, bite, and do it again.</summary>
	public sealed class HuntSchedule : BaseSchedule
	{
		public GameObject Target { get; set; }

		public override int Priority => SchedulePriorities.Combat;

		protected override void OnStart()
		{
			var shark = Npc as CrysisShark;
			AddTask( new MoveToTask( Target, (shark?.BiteReach ?? 80f) * 0.6f ) { Speed = Npc.Movement?.RunSpeed } );
			AddTask( new BiteTask( Target ) );
		}

		protected override bool ShouldCancel() => !Target.IsValid() || !BaseNpc.IsLiveTarget( Target );
	}

	sealed class BiteTask : BaseTask
	{
		readonly GameObject _target;
		TimeUntil _done;

		public BiteTask( GameObject target ) => _target = target;

		protected override void OnStart()
		{
			_done = 0.8f;
			var shark = Npc as CrysisShark;
			Npc.GetComponent<CharacterAnimator>()?.PlayOnce( "attack", 0.8f );
			if ( !_target.IsValid() || shark is null ) return;
			if ( _target.WorldPosition.Distance( Npc.WorldPosition ) > shark.BiteReach * 1.5f ) return;

			var damageable = _target.Components.Get<Component.IDamageable>( FindMode.EverythingInSelfAndAncestors | FindMode.EverythingInDescendants );
			damageable?.OnDamage( new DamageInfo( shark.BiteDamage, Npc.GameObject, Npc.GameObject ) { Position = _target.WorldPosition, Origin = Npc.WorldPosition } );
		}

		protected override TaskResult OnUpdate() => _done ? TaskResult.Success : TaskResult.Running;
	}
}
