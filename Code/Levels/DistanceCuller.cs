using System;
using System.Collections.Generic;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// Shows only what is near enough to matter. Its children are groups of things that stand close together,
/// each tagged with how far away it is still worth drawing; groups beyond that are switched off whole.
/// </summary>
[Title( "Distance Culler" ), Category( "Crysis Mount" ), Icon( "visibility" )]
public sealed class DistanceCuller : Component
{
	public const string NearTag = "cull_near", MidTag = "cull_mid", FarTag = "cull_far";

	[Property] public float Near { get; set; } = 3500f;
	[Property] public float Mid { get; set; } = 16000f;
	[Property] public float Far { get; set; } = 400000f;

	readonly List<(GameObject Group, Vector3 Centre, float Range)> _groups = new();
	RealTimeSince _checked = 10f;
	int _next;

	protected override void OnStart()
	{
		foreach ( var group in GameObject.Children )
		{
			if ( group.Children.Count == 0 ) continue;

			var sum = Vector3.Zero;
			foreach ( var child in group.Children ) sum += child.WorldPosition;

			float range = group.Tags.Has( NearTag ) ? Near : group.Tags.Has( MidTag ) ? Mid : Far;
			_groups.Add( (group, sum / group.Children.Count, range) );
		}
	}

	protected override void OnUpdate()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() || _groups.Count == 0 || _checked < 0.05f ) return;
		_checked = 0;

		// A slice of the groups each time keeps the cost flat however many there are.
		var eye = camera.WorldPosition;
		int count = Math.Min( _groups.Count, 600 );
		for ( int i = 0; i < count; i++ )
		{
			var (group, centre, range) = _groups[_next];
			_next = ( _next + 1 ) % _groups.Count;
			if ( !group.IsValid() ) continue;

			// A little slack between appearing and vanishing stops things flickering at the edge.
			float distance = centre.Distance( eye );
			if ( group.Enabled && distance > range * 1.08f ) group.Enabled = false;
			else if ( !group.Enabled && distance < range ) group.Enabled = true;
		}
	}
}
