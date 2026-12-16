using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount.Levels;

/// <summary>
/// One of the game's levels as a map to start on, so that it shows up wherever maps are chosen.
/// The map is the level's prefab, set down at the origin.
/// </summary>
public sealed class LevelScene : SceneLoader<GameMount>
{
	readonly string _level;

	LevelScene( string level ) => _level = level;

	public override string Title => char.ToUpperInvariant( _level[0] ) + _level[1..];

	public static int AddAll( GameMount mount, MountContext context )
	{
		var names = new List<string>();
		try
		{
			names.AddRange( mount.LevelNames() );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't list the levels: {e.Message}" );
		}

		foreach ( var name in names )
			context.Add( ResourceType.Scene, $"maps/{name.ToLowerInvariant()}.scene", new LevelScene( name.ToLowerInvariant() ) );

		return names.Count;
	}

	protected override void BuildScene()
	{
		var prefab = GameObject.GetPrefab( Host.AssetPath( $"levels/{_level}.prefab" ) );
		if ( !prefab.IsValid() )
		{
			Log.Warning( $"Crysis: no level called {_level} to build a map from." );
			return;
		}

		var root = prefab.Clone( Vector3.Zero );
		root.Tags.Add( "crysis_level" );
	}
}
