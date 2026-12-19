using System;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// The level's wind: while the level is in the scene, its plants lean and rock with it, harder the stronger it blows.
/// </summary>
[Title( "Level Wind" ), Category( "Crysis Mount" ), Icon( "air" )]
public sealed class LevelWind : Component
{
	/// <summary>Which way it blows, flat.</summary>
	[Property] public Vector3 Way { get; set; } = Vector3.Forward;

	/// <summary>Metres a second, as the level gives it.</summary>
	[Property] public float Speed { get; set; } = 1f;

	protected override void OnEnabled() => Apply( true );
	protected override void OnDisabled() => Apply( false );

	void Apply( bool on )
	{
		if ( Scene is null ) return;
		// A breeze of a metre or two a second is the plants' usual sway; a gale doubles it and more.
		float strength = on ? Math.Clamp( 0.6f + Speed * 0.25f, 0.4f, 3f ) : 1f;
		var way = on && Way.LengthSquared > 0.0001f ? Way.Normal : Vector3.Zero;
		Scene.RenderAttributes.Set( "CrysisWind", new Vector3( way.x, way.y, strength - 1f ) );
	}
}
