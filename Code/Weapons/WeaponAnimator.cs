using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace CrysisMount.Weapons;

/// <summary>
/// Plays the animations a first person weapon model brought with it from the game: it rests in its idle,
/// and one-off animations (a shot, a reload, drawing the weapon) play over that and fall back to it.
/// </summary>
[Title( "Weapon Animator" ), Category( "Crysis Mount" ), Icon( "animation" )]
public sealed class WeaponAnimator : Component
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }

	/// <summary>Objects that ride on a bone of the model, such as the muzzle.</summary>
	[Property] public GameObject Muzzle { get; set; }
	[Property] public string MuzzleBone { get; set; } = "weapon_term";

	string _idle, _current;
	bool _oneShot;
	IReadOnlyList<string> _names;

	static readonly string[] Variants = { "akimbo", "zerog", "raised", "ironsight", "_fc_", "left", "layer", "crawl", "swim", "vehicle" };

	/// <summary>
	/// The plainest animation whose name starts with one of the given words: the two-handed, standing, unzoomed one.
	/// </summary>
	public string Find( params string[] starts )
	{
		_names ??= Renderer.IsValid() && Renderer.Model.IsValid()
			? Enumerable.Range( 0, Renderer.Model.AnimationCount ).Select( i => Renderer.Model.GetAnimationName( i ) ).ToList()
			: new List<string>();

		foreach ( var start in starts )
		{
			var matches = _names.Where( x => x.StartsWith( start, StringComparison.OrdinalIgnoreCase ) ).ToList();
			if ( matches.Count == 0 ) continue;
			return matches.OrderBy( x => Variants.Count( v => x.Contains( v, StringComparison.OrdinalIgnoreCase ) ) ).ThenBy( x => x.Length ).First();
		}

		return null;
	}

	public bool Has( params string[] starts ) => Find( starts ) is not null;

	/// <summary>Whether the weapon is simply being held: in its idle, with nothing playing over it.</summary>
	public bool Resting => !_oneShot && _held is null && _current == _idle && _idle is not null;

	/// <summary>The shortest animation name that starts with one word and has another in it.</summary>
	public string FindWith( string start, string contains )
	{
		Find( start );
		return _names.Where( x => x.StartsWith( start, StringComparison.OrdinalIgnoreCase ) && x.Contains( contains, StringComparison.OrdinalIgnoreCase )
			&& !x.Contains( "akimbo", StringComparison.OrdinalIgnoreCase ) && !x.Contains( "zerog", StringComparison.OrdinalIgnoreCase ) )
			.OrderBy( x => x.Length ).FirstOrDefault();
	}

	/// <summary>Rest in the named animation until told otherwise with null.</summary>
	public void HoldNamed( string name )
	{
		_held = name;
		if ( !_oneShot ) Rest();
	}

	/// <summary>Play the named animation once; nothing happens when the name is null.</summary>
	public void PlayNamed( float rate, string name )
	{
		// A renderer that is switched off has no animation to set.
		if ( name is null || !Renderer.IsValid() || !Renderer.Active || Renderer.Sequence is null ) return;

		_current = name;
		_oneShot = true;
		Renderer.Sequence.Name = name;
		Renderer.Sequence.Looping = false;
		Renderer.Sequence.Time = 0f;
		Renderer.Sequence.PlaybackRate = rate;
	}

	protected override void OnEnabled()
	{
		if ( !Renderer.IsValid() ) return;

		Renderer.UseAnimGraph = false;
		_idle = Find( "idle" );
		Rest();
		// Drawn on the first update: the renderer isn't ready to seek a sequence while it is being enabled.
		_draw = true;
	}

	bool _draw;

	string _held;

	/// <summary>Rest in another pose than the idle (the weapon held up, say) until told otherwise with null.</summary>
	public void Hold( params string[] starts )
	{
		_held = starts is null || starts.Length == 0 || starts[0] is null ? null : Find( starts );
		if ( !_oneShot ) Rest();
	}

	void Rest()
	{
		_oneShot = false;
		string rest = _held ?? _idle;
		if ( rest is null || !Renderer.IsValid() || Renderer.Sequence is null ) return;

		_current = rest;
		Renderer.Sequence.Name = rest;
		Renderer.Sequence.Looping = true;
		Renderer.Sequence.PlaybackRate = 1f;
	}

	/// <summary>How long the named animation runs at its own pace, in seconds; 0 when there is none.</summary>
	public float LengthOf( string name )
	{
		if ( name is null || !Renderer.IsValid() || Renderer.Sequence is null ) return 0f;
		string was = Renderer.Sequence.Name;
		float time = Renderer.Sequence.Time;
		Renderer.Sequence.Name = name;
		float length = Renderer.Sequence.Duration;
		Renderer.Sequence.Name = was;
		Renderer.Sequence.Time = time;
		return length;
	}

	/// <summary>
	/// Play an animation once from its start. With a duration, it is sped up or slowed to take that long.
	/// Returns how long it will run, or 0 if the model has no such animation.
	/// </summary>
	public float Play( float rate, params string[] starts ) => Play( rate, 0f, starts );

	public float Play( float rate, float duration, params string[] starts )
	{
		if ( !Renderer.IsValid() || Renderer.Sequence is null ) return 0f;

		string name = Find( starts );
		if ( name is null ) return 0f;

		_current = name;
		_oneShot = true;
		Renderer.Sequence.Name = name;
		Renderer.Sequence.Looping = false;
		Renderer.Sequence.Time = 0f;

		float length = Renderer.Sequence.Duration;
		if ( duration > 0f && length > 0f ) rate = length / duration;
		Renderer.Sequence.PlaybackRate = rate;
		return rate > 0f ? length / rate : length;
	}

	protected override void OnUpdate()
	{
		if ( !Renderer.IsValid() || !Renderer.Active || Renderer.Sequence is null ) return;

		if ( _draw )
		{
			_draw = false;
			Play( 1f, "select" );
		}

		if ( _oneShot && Renderer.Sequence.IsFinished ) Rest();

		if ( Muzzle.IsValid() && Renderer.TryGetBoneTransform( MuzzleBone, out var bone ) )
		{
			Muzzle.WorldPosition = bone.Position;
			Muzzle.WorldRotation = Renderer.WorldRotation;
		}
	}
}
