using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sandbox;

namespace CrysisMount.Characters;

/// <summary>
/// A level of the game is put into a scene after the scene worked out where one can walk, so the ground it
/// brings has no walkable map. Where a mounted character appears, the part of the map around it is made again.
/// </summary>
public static class NavPatch
{
	const float Cell = 6000f;

	static readonly ConditionalWeakTable<Scene, HashSet<(int, int)>> _done = new();

	public static void Ensure( Scene scene, Vector3 position )
	{
		if ( scene is null || scene.NavMesh is not { IsEnabled: true } mesh || scene.PhysicsWorld is null ) return;

		var done = _done.GetOrCreateValue( scene );
		var key = ((int)MathF.Floor( position.x / Cell ), (int)MathF.Floor( position.y / Cell ));
		if ( !done.Add( key ) ) return;

		var centre = new Vector3( (key.Item1 + 0.5f) * Cell, (key.Item2 + 0.5f) * Cell, position.z );
		_ = mesh.GenerateTiles( scene.PhysicsWorld, BBox.FromPositionAndSize( centre, new Vector3( Cell * 1.4f, Cell * 1.4f, 6000f ) ) );
	}
}
