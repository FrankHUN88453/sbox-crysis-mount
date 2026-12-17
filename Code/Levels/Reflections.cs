using System;
using System.Linq;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// Something for shiny surfaces to mirror. The installed game's metals and glass ask to have their surroundings
/// mirrored on them, and without anything in the scene that takes a picture of those surroundings they have
/// nothing to show and turn out dark. Where a scene has no such thing of its own, this keeps one with the
/// viewer, taking a fresh picture of what is around every few seconds.
/// </summary>
[Title( "Mount Reflections" ), Category( "Crysis Mount" ), Icon( "flare" )]
public sealed class MountReflections : Component
{
	/// <summary>Keep surroundings for shiny surfaces to mirror, in scenes that have none of their own.</summary>
	public static bool Wanted { get; set; } = true;

	/// <summary>How many seconds pass between one picture of the surroundings and the next.</summary>
	public static float Every { get; set; } = 3f;

	/// <summary>How far the picture of the surroundings reaches, in scene units.</summary>
	public static float Reach { get; set; } = 6000f;

	const string Name = "Mount reflections";

	EnvmapProbe _probe;
	Vector3 _takenAt;

	/// <summary>
	/// See that the scene has surroundings to mirror: nothing is done where it has some already, the mount's own or
	/// anyone else's.
	/// </summary>
	public static void Ensure( Scene scene )
	{
		if ( !Wanted || !scene.IsValid() || Application.IsDedicatedServer ) return;
		if ( scene.GetAllComponents<MountReflections>().Any() ) return;
		if ( scene.GetAllComponents<EnvmapProbe>().Any( x => x.Active ) ) return;

		var holder = new GameObject( true, Name );
		holder.NetworkMode = NetworkMode.Never;
		holder.Flags |= GameObjectFlags.NotSaved;
		holder.AddComponent<MountReflections>();
	}

	protected override void OnStart()
	{
		_probe = Components.GetOrCreate<EnvmapProbe>();
		_probe.Mode = EnvmapProbe.EnvmapProbeMode.Realtime;
		_probe.Resolution = EnvmapProbe.CubemapResolution.Small;
		_probe.UpdateStrategy = EnvmapProbe.CubemapDynamicUpdate.TimeInterval;
		_probe.DelayBetweenUpdates = MathF.Max( Every, 0.5f );
		_probe.ZNear = 16f;
		_probe.ZFar = Reach;
		_probe.MaxDistance = Reach;
		_probe.Feathering = 0f;

		// It covers everything about the viewer, and gives way to anything a scene sets up for a place of its own.
		_probe.Bounds = new BBox( -Vector3.One * 60000f, Vector3.One * 60000f );
		_probe.Priority = -10;

		// What is held before the eyes is not part of the surroundings.
		_probe.RenderExcludeTags = new TagSet { "viewmodel", "effect" };
		Follow( true );
	}

	protected override void OnUpdate()
	{
		if ( !Wanted )
		{
			GameObject.Destroy();
			return;
		}

		Follow( false );
	}

	/// <summary>The picture is taken from where the viewer is, moved along once they have gone some way from where it was last taken.</summary>
	void Follow( bool now )
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		var at = camera.WorldPosition + Vector3.Up * 20f;
		if ( !now && ( at - _takenAt ).Length < 250f ) return;
		_takenAt = at;
		WorldPosition = at;
	}
}

/// <summary>Placed in a level the mount builds, so that the level has surroundings to mirror as soon as it is loaded.</summary>
[Title( "Mount Reflection Source" ), Category( "Crysis Mount" ), Icon( "flare" )]
public sealed class ReflectionSource : Component
{
	protected override void OnStart() => MountReflections.Ensure( Scene );
}
