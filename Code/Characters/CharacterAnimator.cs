using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.Npcs;
using Sandbox.Npcs.Schedules;

namespace CrysisMount.Characters;

/// <summary>
/// Plays a mounted character's own animations by how it moves: standing, walking or running, with or without
/// a weapon up, and the walk sped up or slowed to match the ground it really covers.
/// </summary>
[Title( "Character Animator" ), Category( "Crysis Mount" ), Icon( "directions_walk" )]
public sealed partial class CharacterAnimator : Component
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }

	/// <summary>Faster than this is a run, slower a walk.</summary>
	[Property] public float RunAbove { get; set; } = 110f;

	/// <summary>Slower than this is standing still.</summary>
	[Property] public float StandBelow { get; set; } = 6f;

	/// <summary>How fast the walk and run animations go as made, when the model doesn't say.</summary>
	[Property] public float WalkPace { get; set; } = 60f;
	[Property] public float RunPace { get; set; } = 175f;

	readonly HashSet<string> _has = new( StringComparer.OrdinalIgnoreCase );
	Model _known;
	string _playing;
	string _once;
	TimeUntil _onceEnds;
	Vector3 _last;
	Vector3 _velocity;

	/// <summary>Always on guard: standing still is done weapon up, as the game's player stands (playerfullbody.ag).</summary>
	public bool Alert { get; set; }

	/// <summary>Crouched: standing still and walking are done low, with the game's crouch animations.</summary>
	public bool Crouched { get; set; }

	/// <summary>An animation that plays, looping, in place of everything else while set: being held up, say.</summary>
	public string Hold { get; set; }

	/// <summary>Play an animation once over whatever is going on, such as a flinch.</summary>
	public void PlayOnce( string name, float seconds )
	{
		if ( !Has( name ) ) return;
		_once = name;
		_onceEnds = seconds;
	}

	public bool Has( string name ) => _has.Contains( name );

	void Learn()
	{
		_known = Renderer.Model;
		_has.Clear();
		if ( _known is null ) return;
		for ( int i = 0; i < _known.AnimationCount; i++ ) _has.Add( _known.GetAnimationName( i ) );
	}

	float Pace( string name, float fallback )
	{
		string path = _known?.ResourcePath ?? "";
		int at = path.IndexOf( "objects/", StringComparison.OrdinalIgnoreCase );
		if ( at >= 0 ) path = path[at..];
		if ( path.EndsWith( "_c" ) ) path = path[..^2];
		return CharacterLoader.Speeds.TryGetValue( $"{path}|{name}", out float pace ) && pace > 1f ? pace : fallback;
	}

	protected override void OnStart()
	{
		Renderer ??= GetComponentInChildren<SkinnedModelRenderer>();
		_last = WorldPosition;
		if ( !IsProxy ) NavPatch.Ensure( Scene, WorldPosition );
	}

	protected override void OnUpdate()
	{
		if ( !Renderer.IsValid() ) return;
		if ( Renderer.Model != _known ) Learn();
		Renderer.UseAnimGraph = false;

		var npc = GetComponent<BaseNpc>();

		// How fast it really goes over the ground, smoothed: what the mover asks for can differ from what it gets.
		if ( Time.Delta > 0f )
		{
			var moved = (WorldPosition - _last).WithZ( 0f ) / Time.Delta;
			_velocity = _velocity.LerpTo( moved, MathF.Min( 1f, Time.Delta * 8f ) );
		}
		_last = WorldPosition;
		float speed = _velocity.Length;

		string suffix = "";
		bool alert = false;
		string reload = null;
		if ( npc is BaseCombatNpc soldier )
		{
			suffix = !soldier.Weapon.IsValid() ? "_nw"
				: soldier.Weapon is Weapons.MountedWeapon { HoldType: WeaponHolds.Pistol } ? "_pistol" : "";
			alert = soldier.ActiveSchedule?.Priority >= SchedulePriorities.Combat;

			// Reloading, as the game's soldiers do it: the shotgun a shell at a time, the rest a whole clip.
			if ( soldier.Weapon is BaseCombatWeapon { IsReloading: true } held )
				reload = held is Weapons.MountedWeapon { HoldType: WeaponHolds.Shotgun } && Has( "reload_shotgun" ) ? "reload_shotgun"
					: Has( "reload" + suffix ) ? "reload" + suffix : null;
		}

		alert |= Alert;
		string gait = speed < StandBelow ? (alert && suffix == "" ? "aim" : "idle") : speed < RunAbove ? "walk" : "run";
		// Something with no run of its own hurries its walk instead.
		if ( gait == "run" && !Has( "run" + suffix ) && !Has( "run" ) ) gait = "walk";
		string name = Has( gait + suffix ) ? gait + suffix : Has( gait ) ? gait : Has( "idle" ) ? "idle" : null;

		if ( Crouched && Has( "crouch" ) )
		{
			gait = speed < StandBelow ? "crouch" : "crouch_walk";
			name = Has( gait ) ? gait : "crouch";
		}

		float rate = 1f;
		if ( gait is "walk" or "run" or "crouch_walk" && name is not null )
			rate = Math.Clamp( speed / Pace( name, gait == "run" ? RunPace : WalkPace ), 0.5f, 2f );

		// The reload moves only the arms: the legs stand meanwhile, as the game's soldiers stand to reload.
		if ( reload is not null && speed < RunAbove ) { name = reload; rate = 1f; }

		if ( _once is not null )
		{
			if ( _onceEnds ) _once = null;
			else { name = _once; rate = 1f; }
		}

		if ( Hold is not null && Has( Hold ) ) { name = Hold; rate = 1f; }
		else if ( Hold is not null && Has( "idle_nw" ) ) { name = "idle_nw"; rate = 1f; }

		if ( name is not null && name != _playing )
		{
			_playing = name;
			Renderer.Sequence.Name = name;
			Renderer.Sequence.Looping = name == Hold || name != _once && name is not ("reload" or "reload_pistol");
			Renderer.Sequence.Blending = true;
		}

		Renderer.PlaybackRate = rate;
	}
}
