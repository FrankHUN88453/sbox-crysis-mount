using System;
using CrysisMount.Formats;

namespace CrysisMount.Levels;

/// <summary>
/// What the game's own files say about how a placed object behaves: what it weighs, whether it can be pushed,
/// how much it takes to destroy, what happens when it goes, and whether it leaks when holed.
/// A kind of object gives the general answer; a single placed object may overrule parts of it.
/// </summary>
public sealed class PropInfo
{
	public string Model = "";

	/// <summary>A model to show in place of the object once it is destroyed.</summary>
	public string DestroyedModel = "";

	public float Mass, Density;
	public bool RigidBody, Pushable;

	/// <summary>Whether the suit's off hand can take it up and throw it (the entity's bPickable).</summary>
	public bool Pickable;

	public float Health, DamageThreshold;
	public bool BulletProof, BlastProof;

	public bool Explodes;
	public float BlastDamage, BlastRadius, BlastDelay;
	public string BlastEffect = "", BurnEffect = "";
	/// <summary>The mark an explosion leaves on the ground about it, by the game's decal material.</summary>
	public string BlastDecal = "";

	/// <summary>How long loose pieces lie about after it breaks, in seconds; zero when the files don't say.</summary>
	public float DebrisLife;

	public int MaxLeaks;
	public float LeakPush, LeakSeconds;
	public string LeakEffect = "";

	public PropInfo Clone() => new()
	{
		Model = Model, DestroyedModel = DestroyedModel,
		Mass = Mass, Density = Density, RigidBody = RigidBody, Pushable = Pushable, Pickable = Pickable,
		Health = Health, DamageThreshold = DamageThreshold, BulletProof = BulletProof, BlastProof = BlastProof,
		Explodes = Explodes, BlastDamage = BlastDamage, BlastRadius = BlastRadius, BlastDelay = BlastDelay,
		BlastEffect = BlastEffect, BurnEffect = BurnEffect, BlastDecal = BlastDecal, DebrisLife = DebrisLife,
		MaxLeaks = MaxLeaks, LeakPush = LeakPush, LeakSeconds = LeakSeconds, LeakEffect = LeakEffect,
	};

	/// <summary>
	/// Read a block of properties over what is already known. Only what the block mentions changes.
	/// </summary>
	public static PropInfo Read( XmlNode properties, PropInfo known = null )
	{
		var info = known?.Clone() ?? new PropInfo();
		if ( properties is null ) return info;

		string Text( XmlNode node, string name, string fallback ) => node?.Get( name ) is { Length: > 0 } value ? value : fallback;
		float Number( XmlNode node, string name, float fallback ) => node is not null && node.Attributes.ContainsKey( name ) ? node.GetFloat( name, fallback ) : fallback;
		bool Flag( XmlNode node, string name, bool fallback ) => node is not null && node.Attributes.ContainsKey( name ) ? node.Get( name ) == "1" : fallback;

		info.Model = Text( properties, "object_Model", Text( properties, "objModel", Text( properties, "fileModel", info.Model ) ) );
		info.DestroyedModel = Text( properties, "object_ModelDestroyed", Text( properties, "fileModelDestroyed", info.DestroyedModel ) );
		info.Health = Number( properties, "fHealth", info.Health );
		info.DamageThreshold = Number( properties, "fDamageTreshold", info.DamageThreshold );
		info.Explodes = Flag( properties, "bExplode", info.Explodes );

		// Some kinds keep their weight on the object itself rather than in a physics block.
		info.Mass = Number( properties, "fMass", info.Mass );
		info.Density = Number( properties, "fDensity", info.Density );
		info.RigidBody = Flag( properties, "bRigidBody", info.RigidBody );
		info.Pushable = Flag( properties, "bPushableByPlayers", info.Pushable );
		info.Pickable = Flag( properties, "bPickable", info.Pickable );

		var physics = properties.Child( "Physics" );
		if ( physics is not null )
		{
			info.Mass = Number( physics, "Mass", info.Mass );
			info.Density = Number( physics, "Density", info.Density );
			info.RigidBody = Flag( physics, "bRigidBody", info.RigidBody );
			info.Pushable = Flag( physics, "bPushableByPlayers", info.Pushable );
		}

		var breakage = properties.Child( "Breakage" );
		info.DebrisLife = Number( breakage, "fLifeTime", info.DebrisLife );

		var blast = properties.Child( "Explosion" ) ?? properties.Child( "Destruction" );
		if ( blast is not null )
		{
			info.BlastDamage = Number( blast, "Damage", info.BlastDamage );
			info.BlastRadius = Number( blast, "Radius", info.BlastRadius );
			info.BlastDelay = Number( blast, "Delay", info.BlastDelay );
			info.BlastEffect = Text( blast, "Effect", info.BlastEffect );
			info.BlastDecal = Text( blast, "Decal", info.BlastDecal );
			info.Explodes = Flag( blast, "bExplode", info.Explodes );

			var waiting = blast.Child( "DelayEffect" );
			if ( waiting is not null && waiting.Get( "bHasDelayEffect", "1" ) != "0" )
				info.BurnEffect = Text( waiting, "Effect", info.BurnEffect );
		}

		var weak = properties.Child( "Vulnerability" );
		if ( weak is not null )
		{
			info.BulletProof = !Flag( weak, "bBullet", !info.BulletProof );
			info.BlastProof = !Flag( weak, "bExplosion", !info.BlastProof );
		}

		var leak = properties.Child( "Leak" );
		if ( leak is not null )
		{
			info.MaxLeaks = (int)Number( leak, "MaxLeaks", info.MaxLeaks );
			info.LeakPush = Number( leak, "PressureImpulse", info.LeakPush );

			// A leak lasts until the pressure or what is inside runs out, whichever the files have going first.
			float pressure = Number( leak, "Pressure", 5f ), pressureDecay = Number( leak, "PressureDecay", 2f );
			float volume = Number( leak, "Volume", 5f ), volumeDecay = Number( leak, "VolumeDecay", 1.5f );
			// Without pressure (a barrel of oil) it runs until it is empty.
			float byPressure = pressure <= 0f ? float.MaxValue : pressureDecay > 0.01f ? pressure / pressureDecay : 10f;
			float byVolume = volumeDecay > 0.01f ? volume / volumeDecay : 10f;
			info.LeakSeconds = Math.Clamp( MathF.Min( byPressure, byVolume ), 1f, 20f );
			info.LeakEffect = Text( leak.Child( "Effect" ), "Effect", info.LeakEffect );
		}

		return info;
	}
}
