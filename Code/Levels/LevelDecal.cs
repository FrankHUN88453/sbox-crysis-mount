using System;
using System.Collections.Generic;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// One of the decals the level lays over its ground and walls: a scorch, a stain, a road marking, a crack.
/// Its picture is made from the game's material when the object starts, since a prefab cannot carry it.
/// </summary>
[Title( "Level Decal" ), Category( "Crysis Mount" ), Icon( "texture" )]
public sealed class LevelDecal : Component
{
	/// <summary>The game's decal material.</summary>
	[Property] public string Material { get; set; } = "";

	/// <summary>Width and height in inches.</summary>
	[Property] public Vector2 Size { get; set; } = new( 40f, 40f );

	/// <summary>How far it reaches into what it lies on, in inches.</summary>
	[Property] public float Depth { get; set; } = 20f;

	[Property] public int Layer { get; set; }

	static readonly Dictionary<string, DecalDefinition> _looks = new( StringComparer.OrdinalIgnoreCase );

	protected override void OnStart()
	{
		var mount = GameMount.Current;
		if ( mount is null || string.IsNullOrEmpty( Material ) || Application.IsDedicatedServer ) return;

		DecalDefinition look;
		lock ( _looks )
		{
			if ( !_looks.TryGetValue( Material, out look ) )
			{
				look = mount.LoadDecal( Material ) is { } found
					? new DecalDefinition { ColorTexture = found.Color, NormalTexture = found.Normal, Tint = found.Tint, Width = 1f, Height = 1f }
					: null;
				_looks[Material] = look;
			}
		}
		if ( look is null ) return;

		var decal = Components.Create<Decal>();
		decal.Decals = new List<DecalDefinition> { look };
		decal.Size = Size;
		decal.Depth = Depth;
		decal.SortLayer = (uint)Math.Max( Layer, 0 );
		decal.Transient = false;
	}
}
