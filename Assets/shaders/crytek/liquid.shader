// crytek/liquid: a body of liquid as the game's Liquid shader draws it (its compiled form in the installed game's shader
// cache: liquid@LiquidVS and @LiquidPS). The game colours what lies behind the liquid as lerp( scene, LiquidColor, fog ),
// where fog = 1 - exp( -FogDensity * thickness ) and the thickness is how much of the liquid, up to a metre, lies between
// its face and the scene (taken here at that metre: s&box does not hand these surfaces the scene's depth). That lerp is an alpha blend with the fog as alpha, which is how it is drawn here. The game also
// bends the scene it reads through a drifting relief of the engine's perlin noise normals; that needs a copy of the
// frame, which s&box hands a surface only unreliably, so the bend is left out. Its values are read from the game's files.
import sbox.surface.v1;

[NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekLiquid : ISurface
{
	[Feature, Blend( BlendMode.Alpha )] bool Clear;

	[Group( "Liquid", 20 ), Color] float3 LiquidColor = float3( 0.1, 0.2, 0.38 );
	[Group( "Liquid", 20 )] float FogDensity = 0.25;
	[Group( "Liquid", 20 )] float HdrDynamic = 0;

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		o.Albedo = 0;
		o.Metalness = 0;
		o.Roughness = 1;
		o.Unlit = true;
		o.Specular = false;
		o.ScreenReflections = false;
		o.Transmission = 0;
		o.Opacity = 1;
	}

	public float4 Shade<L : ISurfaceLighting>( SurfaceInput i, L lighting, inout SurfaceOutput o )
	{
		Evaluate( i, o );
		// The scene's depth is not handed to these surfaces, so the thickness is taken at the game's own limit of a metre:
		// the eggs' liquid is deeper than that wherever it is seen.
		float thickness = 1.0;
		float fog = max( 1.0 - exp( -thickness * FogDensity ), 0.0 );
		return float4( LiquidColor * ( 1.0 + HdrDynamic ), fog );
	}
}
