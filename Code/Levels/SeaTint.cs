using System;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// Gives a level's sea its own colour, on the engine's water shader (the one its water bodies draw with: the stock
/// water_clear material uses a simpler one, and a body given that falls back to its default solid blue). Mostly
/// see-through, as the game's sea is: the shallows show their floor and the light on it, and the colour deepens as far
/// as the level's ocean fog lets light through. Made when the level starts, as the shader can't be made while loading.
/// </summary>
[Title( "Sea Tint" ), Category( "Crysis Mount" ), Icon( "water" )]
public sealed class SeaTint : Component
{
	/// <summary>The level's ocean fog colour at the water's lightness.</summary>
	[Property] public Vector3 Colour { get; set; } = new( 0.01f, 0.171f, 0.262f );

	/// <summary>How deep, in inches, before the sea's colour hides what lies under it.</summary>
	[Property] public float Clear { get; set; } = 600f;

	/// <summary>How much of the surface is its own colour rather than what is seen through it.</summary>
	[Property] public float Opacity { get; set; } = 0.3f;

	protected override void OnStart()
	{
		var water = Components.Get<WaterBody>();
		if ( !water.IsValid() ) return;
		var sea = Material.Create( $"crysis_sea_{GameObject.Id:N}", "shaders/water.shader" );
		if ( sea is null || sea.Shader is null || !sea.Shader.IsValid() || sea.Shader.ResourcePath.Contains( "error", StringComparison.OrdinalIgnoreCase ) ) return;
		sea.Set( "SurfaceColor", Colour );
		sea.Set( "UndersideColor", Colour );
		sea.Set( "WaterFogColor", Colour );
		sea.Set( "Opacity", Opacity );
		sea.Set( "WaterFogDepthRange", new Vector2( 0f, Clear ) );
		water.Material = sea;
	}
}
