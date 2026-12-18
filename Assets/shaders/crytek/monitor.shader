// crytek/monitor: a screen as the game's Monitor shader draws it (Shaders/HWScripts/CryFX/Monitor.cfx in the installed
// game): its picture glows by itself, wobbled by a drifting noise, its colours pulled apart towards its rim, striped by
// interlacing that rolls with its vertical sync, speckled with grain; the lights shine on it by a Fresnel term of its own.
// The pictures (the engine's noise and grain among them) and the values are read from the game's files at run time.
import sbox.surface.v1;

[NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekMonitor : ISurface
{
	// How it lies over what is behind: replacing it, blended by its opacity, or added to it (the material's flags).
	[Feature, Options( "Opaque | Blended | Added" ), Range( 0, 2 ), BlendMap( BlendMode.Opaque, BlendMode.Alpha, BlendMode.Additive )] int Blending;

	[Sampler( Filter.Trilinear, Address.Wrap )] SamplerState MonitorWrap;
	[Sampler( Filter.Point, Address.Wrap )] SamplerState MonitorPoint;

	[Group( "Screen", 10 )] Texture2D Color;
	[Group( "Screen", 10 )] Texture2D Mask;
	[Group( "Screen", 10 )] Texture2D Gloss;
	[Group( "Screen", 10 )] Texture2D Deform;
	[Group( "Screen", 10 )] Texture2D Grain;
	[Group( "Screen", 10 )] float2 Repeats = 1;

	[Group( "Screen", 20 ), Color] float3 MaterialColor = 1;
	[Group( "Screen", 20 ), Color] float3 SpecularColor = 0;
	[Group( "Screen", 20 ), Range( 0, 16 )] float GlowAmount = 1;
	[Group( "Screen", 20 ), Range( 0, 1 )] float Opacity = 1;
	[Group( "Screen", 20 ), Range( 0, 1 )] float Smoothness = 0.5;

	[Group( "Effects", 30 ), Range( 0, 1 )] float DeformAmount = 0;
	[Group( "Effects", 30 )] float2 DeformTilling = 1;
	[Group( "Effects", 30 ), Range( 0, 4 )] float DeformFreq = 0;
	[Group( "Effects", 30 ), Range( 0, 2 )] float InterlacingAmount = 0;
	[Group( "Effects", 30 ), Range( 0, 20 )] float InterlacingTilling = 0.25;
	[Group( "Effects", 30 ), Range( 0, 10 )] float VSyncFreq = 0;
	[Group( "Effects", 30 ), Range( 0, 1 )] float ChromaShift = 0;
	[Group( "Effects", 30 ), Range( 0, 16 )] float GrainAmount = 0;
	[Group( "Effects", 30 ), Range( 0, 64 )] float GrainTilling = 0;
	[Group( "Effects", 30 ), Range( 0, 1 )] float GrainSaturation = 1;
	[Group( "Effects", 30 ), Range( 0, 32 )] float FresnelScale = 1;
	[Group( "Effects", 30 ), Range( 0, 5 )] float FresnelPower = 4;
	[Group( "Effects", 30 ), Range( 0, 1 )] float FresnelBias = 1;

	// The mount's own match of the game's brightness range to this engine's.
	[Group( "Screen", 40 ), Range( 0, 8 )] float BrightnessScale = 1;

	static float Hash( float2 p )
	{
		return frac( sin( dot( p, float2( 12.9898, 78.233 ) ) ) * 43758.5453 );
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float2 uv = i.Uv * Repeats;
		float2 maskUv = i.Uv;

		// The wobble: the engine's noise of normals, drifting with time.
		float2 wobble = Deform.SampleLevel( MonitorWrap, uv * DeformTilling + DeformFreq * i.Time, 0 ).xy * 2.0 - 1.0;
		uv += wobble * DeformAmount;
		maskUv += wobble * DeformAmount;

		// Each colour read a little further out from the middle than the next.
		float4 base = Color.Sample( MonitorWrap, ( uv - 0.5 ) * ( 1.0 + 0.1 * ChromaShift ) + 0.5 );
		base.g = Color.Sample( MonitorWrap, ( uv - 0.5 ) * ( 1.0 + 0.05 * ChromaShift ) + 0.5 ).g;
		base.b = Color.Sample( MonitorWrap, ( uv - 0.5 ) * ( 1.0 + 0.0125 * ChromaShift ) + 0.5 ).b;
		base *= Mask.Sample( MonitorWrap, maskUv );

		// Interlacing: every other band of lines brighter, rolling with the vertical sync.
		base *= frac( uv.y * 32.0 * InterlacingTilling + VSyncFreq * i.Time ) > 0.5 ? 1.0 + InterlacingAmount : 1.0 - InterlacingAmount;

		// Grain: the engine's grain picture, laid at a new random place each frame as the game does.
		float2 jump = float2( Hash( floor( i.Time * 30.0 ).xx ), Hash( floor( i.Time * 30.0 ).xx + 7.0 ) );
		float3 grain = Grain.Sample( MonitorPoint, ( uv + jump ) * GrainTilling ).rgb;
		base.rgb *= 1.0 + lerp( dot( grain, 0.33 ).xxx, grain, GrainSaturation ) * GrainAmount;

		float alpha = base.a * Opacity;
		float3 glow = GlowAmount * base.rgb * MaterialColor * alpha;

		o.Albedo = 0;
		o.Metalness = 0;
		o.Roughness = saturate( 1.0 - Smoothness );
		o.Emission = max( glow, 0 ) * BrightnessScale;
		o.Specular = false;
		o.ScreenReflections = false;
		o.Transmission = 0;
		o.Opacity = alpha;
	}

	// Its own glow, with the lights' shine on it by the game's Fresnel term, as bright as its gloss and specular colour.
	public float4 Shade<L : ISurfaceLighting>( SurfaceInput i, L lighting, inout SurfaceOutput o )
	{
		Evaluate( i, o );
		float3 color = o.Emission;
		float3 shine = SpecularColor * i.Sample( Gloss, i.Uv * Repeats ).rgb;
		if ( dot( shine, 1 ) > 0.0001 )
		{
			float facing = saturate( dot( o.Normal, normalize( i.View ) ) );
			float fresnel = FresnelBias + FresnelScale * pow( 1.0 - facing, FresnelPower );
			SurfaceLight light = lighting.LightMaterialWithSpecular( o, shine );
			color += light.Specular * fresnel;
		}
		// What adds its light is not fogged over (the fog lies on what is behind it already).
		if ( Blending == 2 ) return float4( color * o.Opacity, o.Opacity );
		if ( lighting.FogEnabled() ) color = lighting.VolumetricFog( lighting.Fog( color ) );
		return float4( color, o.Opacity );
	}
}
