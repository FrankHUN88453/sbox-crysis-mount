// crytek/glass: glass as the game's Glass shader draws it (Shaders/HWScripts/CryFX/Glass.cfx in the installed game):
// what lies behind is seen through it, bent by its relief, and tinted by its colour as far as its tint amount says; its
// own colour is lit by the lights, with light let through from behind; the environment is mirrored in it by a Fresnel
// term of its own bias, scale and power, as glossy as its gloss picture. The values are read from the game's material
// files at run time.
import sbox.surface.v1;

[NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "bWantsFBCopyTexture" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekGlass : ISurface
{
	[Feature, Blend( BlendMode.Alpha )] bool Clear;

	[Engine( EngineResource.FrameBufferCopy )] Texture2D GlassBehind;
	[Sampler( Filter.Trilinear, Address.Mirror )] SamplerState GlassMirror;

	// The game's pictures: colour (its alpha says where the glass is tinted), relief, and gloss.
	[Group( "Glass", 10 )] Texture2D Color;
	[Group( "Glass", 10 )] Texture2D Normal;
	[Group( "Glass", 10 )] Texture2D Gloss;
	[Group( "Glass", 10 )] float2 Repeats = 1;

	// The material's own colours and values.
	[Group( "Glass", 20 ), Color] float3 MaterialColor = 1;
	[Group( "Glass", 20 ), Color] float3 SpecularColor = 1;
	[Group( "Glass", 20 ), Color] float3 FilterColor = 1;
	[Group( "Glass", 20 ), Range( 0, 1 )] float Opacity = 1;
	[Group( "Glass", 20 ), Range( 0, 1 )] float Smoothness = 0.9;
	[Group( "Glass", 30 ), Range( 0, 1 )] float TintAmount = 1;
	[Group( "Glass", 30 ), Range( 0, 2 )] float RefrBumpScale = 0.1;
	[Group( "Glass", 30 ), Range( 0, 1 )] float RefrDepthScale = 0;
	[Group( "Glass", 30 ), Range( 0, 1 )] float FresnelBias = 1;
	[Group( "Glass", 30 ), Range( 0, 32 )] float FresnelScale = 1;
	[Group( "Glass", 30 ), Range( 0, 5 )] float FresnelPower = 4;
	[Group( "Glass", 30 ), Range( 0, 10 )] float BackLightScale = 1;
	// Whether the material mirrors its surroundings at all (the game's ENVIRONMENT_MAP option).
	[Group( "Glass", 40 ), Range( 0, 1 )] float Mirrors = 1;
	// Units of the scene to a metre of the game's.
	[Group( "Glass", 50 ), Range( 1, 100 )] float UnitScale = 39.37;

	float3 Behind( SurfaceInput i, float2 screen )
	{
		screen = clamp( screen, 0.001, 0.999 );
		return GlassBehind.SampleLevel( GlassMirror, screen * i.FrameBufferUvScale, 0 ).rgb;
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float2 uv = i.Uv * Repeats;
		float4 picture = i.Sample( Color, uv );
		float3 bump = i.Sample( Normal, uv ).xyz * 2.0 - 1.0;
		float3 gloss = i.Sample( Gloss, uv ).rgb;

		float3 diffuse = picture.rgb * FilterColor;
		float tint = TintAmount * picture.a;
		float3 normal = normalize( bump.x * normalize( i.TangentU ) - bump.y * normalize( i.TangentV ) + max( bump.z, 0.001 ) * i.Normal );

		// The scene behind, shifted by the relief: more the further the glass is, as much as RefrDepthScale says, and only
		// where what is shifted to lies behind the glass.
		float depth = i.ViewDistance / UnitScale;
		float shift = RefrBumpScale * 0.1 * lerp( 1.0, 10.0 * depth, RefrDepthScale );
		float2 offset = bump.xy * float2( 1, -1 ) * shift;
		float sceneDepth = length( i.ScenePosition ) / UnitScale;
		float2 screen = i.ScreenUv + offset * saturate( sceneDepth - depth );
		float3 through = Behind( i, screen );

		// Tinted by the glass's colour where it is tinted, as the game has it, and by the material's colour.
		float3 seen = through * saturate( diffuse + ( 1.0 - tint ) ) * MaterialColor;

		o.Albedo = MaterialColor * diffuse * tint;
		o.Metalness = 0;
		o.Roughness = saturate( 1.0 - Smoothness );
		o.Normal = normal;
		o.Emission = seen * ( 1.0 - tint );
		o.Specular = false;
		o.ScreenReflections = false;
		o.Transmission = 0;
		o.Opacity = Opacity;

	}

	// Lit as the game lights its glass: the glass's own colour by the lights and the ambient, the lights' shine and the
	// mirrored environment by the game's Fresnel term, over what is seen through it.
	public float4 Shade<L : ISurfaceLighting>( SurfaceInput i, L lighting, inout SurfaceOutput o )
	{
		// The engine leaves the whole of a self-lit surface to it: the material is read first.
		Evaluate( i, o );
		float3 gloss = i.Sample( Gloss, i.Uv * Repeats ).rgb * SpecularColor;
		float facing = saturate( dot( o.Normal, normalize( i.View ) ) );
		float fresnel = FresnelBias + FresnelScale * pow( 1.001 - facing, FresnelPower );

		SurfaceOutput lit = lighting.ApplyDecals( o );
		lit.Roughness = max( 0.02, lit.Roughness );
		SurfaceLight light = lighting.LightMaterialWithSpecular( lit, gloss );

		float3 diffuse = ( light.Diffuse + light.IndirectDiffuse ) * light.DiffuseColor;
		float3 shine = light.Specular;
		float3 mirrored = Mirrors > 0.5 ? lighting.Environment( lit.Normal, lit.Roughness ) * gloss * fresnel : 0;
		float3 color = diffuse + shine + mirrored + lit.Emission;
		if ( lighting.FogEnabled() ) color = lighting.VolumetricFog( lighting.Fog( color ) );
		return float4( color, Opacity );
	}
}
