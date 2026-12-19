using System;
using System.Collections.Generic;
using CrysisMount.Formats;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// A cloud as the game builds one: a cluster of soft sprites from its cloud file, each a tile of the material's picture,
/// always facing the viewer. A cloud that moves drifts along and comes round again within the box the level gives it.
/// </summary>
[Title( "Level Cloud" ), Category( "Crysis Mount" ), Icon( "cloud" )]
public sealed class LevelCloud : Component
{
	/// <summary>The game's cloud file, listing the sprites.</summary>
	[Property] public string CloudFile { get; set; } = "";

	/// <summary>The material the level dresses it in, overruling the cloud file's own.</summary>
	[Property] public string Material { get; set; } = "";

	/// <summary>Metres in the cloud file to this engine's units, the cloud's scale included.</summary>
	[Property] public float Scale { get; set; } = GameMount.Scale;

	/// <summary>Drift in inches a second, and the box (inches, from the middle out) it comes round in.</summary>
	[Property] public Vector3 Drift { get; set; }
	[Property] public Vector3 LoopBox { get; set; }

	Vector3 _start;

	protected override void OnStart()
	{
		_start = LocalPosition;
		var mount = GameMount.Current;
		if ( mount is null || Application.IsDedicatedServer ) return;

		var data = mount.ReadFile( PakFile.Normalize( CloudFile ) );
		var root = data is null ? null : XmlNode.Parse( data );
		if ( root is null ) return;

		string material = !string.IsNullOrEmpty( Material ) ? Material : root.Get( "Material", "" );
		if ( mount.MaterialPicture( material ) is not { } look ) return;

		int across = Math.Max( root.GetInt( "TextureNumCols", 1 ), 1 ), down = Math.Max( root.GetInt( "TextureNumRows", 1 ), 1 );
		var tiles = mount.LoadTiles( look.Picture, across, down );
		if ( tiles is null || tiles.Length == 0 ) return;

		foreach ( var sprite in root.ChildrenNamed( "Sprite" ) )
		{
			var at = Numbers( sprite.Get( "Pos" ) );
			if ( at.Length != 3 ) continue;
			int tile = Math.Clamp( sprite.GetInt( "texID", 0 ), 0, tiles.Length - 1 );
			if ( tiles[tile] is null ) continue;

			var go = new GameObject( GameObject, true, "Puff" );
			go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			go.LocalPosition = new Vector3( at[1], -at[0], at[2] ) * Scale;

			var drawn = go.AddComponent<SpriteRenderer>();
			drawn.Sprite = Sprite.FromTexture( tiles[tile] );
			float size = sprite.GetFloat( "Radius", 10f ) * 2f * Scale;
			drawn.Size = new Vector2( size, size );
			drawn.Billboard = SpriteRenderer.BillboardMode.Always;
			drawn.Color = look.Tint.WithAlpha( MathF.Max( look.Tint.a, 0.3f ) );
			drawn.Lighting = false;
			drawn.Shadows = false;
			drawn.IsSorted = true;
			drawn.FogStrength = 0.6f;
		}
	}

	protected override void OnUpdate()
	{
		if ( Drift == Vector3.Zero ) return;

		var moved = LocalPosition + Drift * Time.Delta - _start;
		// Past the edge of its box it comes round from the other side.
		if ( LoopBox.x > 0f && MathF.Abs( moved.x ) > LoopBox.x ) moved.x -= MathF.Sign( moved.x ) * LoopBox.x * 2f;
		if ( LoopBox.y > 0f && MathF.Abs( moved.y ) > LoopBox.y ) moved.y -= MathF.Sign( moved.y ) * LoopBox.y * 2f;
		LocalPosition = _start + moved;
	}

	static float[] Numbers( string text )
	{
		if ( string.IsNullOrWhiteSpace( text ) ) return Array.Empty<float>();
		var parts = text.Split( ',' );
		var values = new float[parts.Length];
		for ( int i = 0; i < parts.Length; i++ )
			if ( !float.TryParse( parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i] ) ) return Array.Empty<float>();
		return values;
	}
}
