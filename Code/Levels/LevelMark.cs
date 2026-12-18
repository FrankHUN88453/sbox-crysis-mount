using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// Marks the root of one of the game's levels set down in the scene, with the level's folder name, so that what
/// belongs to the level (its map seen from above, for one) can be found from where it stands.
/// </summary>
[Hide]
public sealed class LevelMark : Component
{
	[Property] public string Level { get; set; } = "";

	/// <summary>
	/// The spot in the game's own terms (metres, x to the east, y to the north) that stands at the root: the level is
	/// set down about its starting point, not about the game's origin.
	/// </summary>
	[Property] public Vector3 Origin { get; set; }

	/// <summary>Where a point of the scene lies in the game's own terms.</summary>
	public Vector2 ToGame( Vector3 world )
	{
		var local = WorldTransform.PointToLocal( world ) / GameMount.Scale;
		return new Vector2( -local.y + Origin.x, local.x + Origin.y );
	}

	/// <summary>Where a spot in the game's own terms lies in the scene, at the given height.</summary>
	public Vector3 ToScene( Vector2 game, float z )
	{
		var world = WorldTransform.PointToWorld( new Vector3( game.y - Origin.y, -( game.x - Origin.x ), 0f ) * GameMount.Scale );
		return world.WithZ( z );
	}

	/// <summary>The level set down in the scene, if there is one.</summary>
	public static LevelMark Find( Scene scene )
	{
		if ( scene is null ) return null;
		foreach ( var mark in scene.GetAllComponents<LevelMark>() ) return mark;

		// A level set down before the mark was kept with it: its root is named after it and holds its ground.
		var mount = GameMount.Current;
		if ( mount is null ) return null;
		foreach ( var level in mount.LevelNames() )
			foreach ( var root in scene.Children )
				if ( string.Equals( root.Name, level, System.StringComparison.OrdinalIgnoreCase ) && root.Children.Exists( c => c.Name == "Ground" ) )
				{
					var mark = root.AddComponent<LevelMark>();
					mark.Flags |= ComponentFlags.NotSaved;
					mark.Level = level;
					return mark;
				}
		return null;
	}
}
