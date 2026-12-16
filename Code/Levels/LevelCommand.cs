using System;
using System.Linq;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// Swaps the map the game is running for one of the mounted game's levels.
/// </summary>
public static class LevelCommand
{
	const string Tag = "crysis_level";

	[ConCmd( "crysis_level", Help = "Replace the current map with one of the Crysis mount's levels, e.g. crysis_level island." )]
	public static void Load( string level = "island" )
	{
		var scene = Game.ActiveScene;
		if ( !scene.IsValid() ) return;

		if ( !Networking.IsHost )
		{
			Log.Warning( "crysis_level: only the host can change the level." );
			return;
		}

		var prefab = GameObject.GetPrefab( $"mount://{GameMount.MountIdent}/levels/{level.ToLowerInvariant()}.prefab" );
		if ( !prefab.IsValid() )
		{
			var known = GameMount.Current?.LevelNames().Select( x => x.ToLowerInvariant() ).ToList();
			Log.Warning( $"crysis_level: no level called {level}. There are: {( known is null ? "none - is the mount on?" : string.Join( ", ", known ) )}" );
			return;
		}

		// The map that was running goes, and so does a level brought in earlier.
		foreach ( var map in scene.GetAllComponents<MapInstance>().ToList() )
		{
			map.UnloadMap();
			map.Enabled = false;
		}

		foreach ( var old in scene.GetAllObjects( true ).Where( x => x.Tags.Has( Tag ) && x.Parent == scene ).ToList() )
			old.Destroy();

		var root = prefab.Clone( Vector3.Zero );
		root.Tags.Add( Tag );
		root.NetworkSpawn();

		// Everyone starts where the level does: its start is the prefab's own origin, on the ground.
		foreach ( var player in scene.GetAllComponents<PlayerController>() )
			MoveToStart( player.GameObject );

		Log.Info( $"crysis_level: now on {level}" );
	}

	[Rpc.Broadcast]
	static void MoveToStart( GameObject player )
	{
		if ( !player.IsValid() || player.IsProxy ) return;

		player.WorldPosition = Vector3.Up * 60f;
		var body = player.Components.Get<Rigidbody>();
		if ( body.IsValid() ) body.Velocity = Vector3.Zero;
	}
}
