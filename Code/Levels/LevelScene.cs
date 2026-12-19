using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount.Levels;

/// <summary>
/// One of the game's levels as a map to start on, so that it shows up wherever maps are chosen.
/// The map is the level's prefab, set down at the origin.
/// </summary>
public sealed class LevelScene : SceneLoader<GameMount>, IThumbnailProvider
{
	readonly string _level;
	Texture _thumbnail;
	bool _thumbnailTried;

	/// <summary>
	/// The level's own picture, the one the game shows when the level is chosen (Levels/island/Island_preview.dds),
	/// or its loading screen when it has none.
	/// </summary>
	public Texture Thumbnail
	{
		get
		{
			if ( _thumbnail is not null || _thumbnailTried ) return _thumbnail;
			_thumbnailTried = true;
			var mount = Host ?? GameMount.Current;
			if ( mount is null ) return null;
			string named = char.ToUpperInvariant( _level[0] ) + _level[1..];
			foreach ( var file in new[] { $"{named}_preview.dds", $"{_level}_preview.dds", $"{named}_Loading.dds", "loading.dds" } )
			{
				var rgba = mount.ReadLevelPicture( _level, file, 1024, out int width, out int height );
				if ( rgba is null || width <= 0 ) continue;
				_thumbnail = Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( $"crytek_level_{_level}" ).WithData( rgba ).Finish();
				break;
			}
			return _thumbnail;
		}
	}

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
