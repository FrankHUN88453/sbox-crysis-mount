using System;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// How a placed object behaves is the game's own account of it: whether it can be moved and what it weighs,
/// what it takes to destroy and what happens then, whether it leaks when holed. Shared by the levels and by
/// the objects that can be spawned on their own.
/// </summary>
public static class PropSetup
{
	public static void Apply( GameMount host, GameObject go, Model model, string file, PropInfo given, bool loose, float placedMass, float damageScale )
	{
		var info = given ?? new PropInfo();
		var extent = model.Bounds.Size * go.LocalScale;
		float longest = MathF.Max( extent.x, MathF.Max( extent.y, extent.z ) );
		bool movable = given is null ? loose : info.RigidBody;

		// Only models small enough to have a hull of their own can be set moving.
		if ( movable && longest < 230f )
		{
			var rigid = go.AddComponent<Rigidbody>();
			rigid.StartAsleep = true;

			// A stated weight is used as it is; a density is turned into one by how much room the thing takes up,
			// reckoning that it fills about a third of the box around it.
			float volume = extent.x * extent.y * extent.z / ( GameMount.Scale * GameMount.Scale * GameMount.Scale );
			float mass = info.Mass > 0f ? info.Mass : placedMass > 0f ? placedMass : info.Density > 0f ? info.Density * volume * 0.33f : 0f;
			if ( mass > 0f ) rigid.MassOverride = Math.Clamp( mass, 0.5f, 5000f );
			go.AddComponent<Items.Loose>();

			// What the game marks as pickable the suit's off hand takes up and throws.
			if ( info.Pickable ) go.AddComponent<Items.Pickable>();
		}

		if ( info.MaxLeaks > 0 )
		{
			var leaky = go.AddComponent<Items.Leaky>();
			leaky.MaxLeaks = info.MaxLeaks;
			// Only what is under pressure pushes itself about; a barrel of oil just runs out.
			leaky.Push = info.LeakPush;
			leaky.Seconds = info.LeakSeconds;
			leaky.Effect = info.LeakEffect;
		}

		// It can be destroyed if the game gives it health, or if its model carries a broken state.
		bool carriesBroken = host.BrokenParts( file ).Count > 0;
		if ( info.Health > 0f || carriesBroken )
		{
			var breakable = go.AddComponent<Items.Breakable>();
			breakable.File = file;
			breakable.Health = info.Health > 0f ? info.Health * damageScale : Math.Clamp( extent.Length * 0.6f, 15f, 120f );
			breakable.Threshold = info.DamageThreshold * damageScale;
			breakable.BulletProof = info.BulletProof;
			breakable.BlastProof = info.BlastProof;
			breakable.Explosive = info.Explodes && info.BlastRadius > 0.5f;
			breakable.BlastRadius = Math.Clamp( info.BlastRadius, 1f, 25f ) * GameMount.Scale;
			breakable.BlastDamage = info.BlastDamage * damageScale;
			breakable.BlastEffect = info.BlastEffect;
			breakable.BlastDecal = info.BlastDecal;
			breakable.Fuse = info.BlastDelay;
			breakable.BurnEffect = info.BurnEffect;
			breakable.DebrisLife = info.DebrisLife;
			if ( info.DestroyedModel.Length > 0 && host.FileExists( info.DestroyedModel ) )
				breakable.DestroyedModel = host.AssetPath( GameMount.ModelPath( info.DestroyedModel ) );
		}
	}
}
