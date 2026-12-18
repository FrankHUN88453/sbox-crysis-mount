// crytek/hologram: a hologram as the game's Hologram shader draws it (Shaders/HWScripts/CryFX/Hologram.cfx in the
// installed game): light only, added to what is behind, brightest at its rim by a Fresnel term of its own, in its edge
// colour, its picture and glow, coloured along a gradient by how squarely it is seen, and broken up by the engine's
// interference picture laid twice across the screen and rolling against itself. The pictures and values are read from
// the game's files at run time.
import sbox.surface.v1;

[NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekHologram : ISurface
{
	[Feature, Blend( BlendMode.Additive )] bool Glow;

	[Sampler( Filter.Trilinear, Address.Wrap )] SamplerState HologramWrap;
	[Sampler( Filter.Bilinear, Address.Clamp )] SamplerState HologramClamp;

	[Group( "Hologram", 10 )] Texture2D Color;
	[Group( "Hologram", 10 )] Texture2D Normal;
	[Group( "Hologram", 10 )] Texture2D Decal;
	[Group( "Hologram", 10 )] Texture2D Gradient;
	[Group( "Hologram", 10 )] Texture2D Interference;
	[Group( "Hologram", 10 )] float2 Repeats = 1;

	[Group( "Hologram", 20 ), Color] float3 EdgeColor = 1;
	[Group( "Hologram", 20 ), Range( 0, 16 )] float GlowAmount = 1;
	[Group( "Hologram", 20 ), Range( 0, 1 )] float FresnelBias = 0;
	[Group( "Hologram", 20 ), Range( 0, 10 )] float FresnelPower = 5;
	[Group( "Hologram", 30 ), Range( 0, 10 )] float InterferenceSpeedScale = 1;
	[Group( "Hologram", 30 ), Range( 0, 10 )] float InterferenceContrast = 1;
	[Group( "Hologram", 30 ), Range( 0, 10 )] float InterferenceSizeScale = 0.9;
	// The mount's own match of the game's brightness range to this engine's.
	[Group( "Hologram", 40 ), Range( 0, 8 )] float BrightnessScale = 1;

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float2 uv = i.Uv * Repeats;
		float4 base = i.Sample( Color, uv );
		float4 decal = i.Sample( Decal, i.Uv );
		base.rgb *= decal.rgb * base.a * decal.a;

		// The interference: the engine's picture, a tile to every 64 pixels of the screen, twice, rolling apart.
		float2 screen = i.ScreenUv * ( i.ViewportSize / 64.0 );
		float roll = i.Time * InterferenceSpeedScale;
		float4 a = Interference.Sample( HologramWrap, screen * float2( 1.0, 1.1 * InterferenceSizeScale ) + float2( 0, roll ) );
		float4 b = Interference.Sample( HologramWrap, screen * float2( 1.0, InterferenceSizeScale ) - float2( 0, roll ) );
		float4 interference = a * b;
		interference = max( lerp( dot( interference, 0.33 ).xxxx, interference, InterferenceContrast ), 0 );

		// Seen squarely or along its rim, with its relief, as the game reckons it.
		float3 bump = i.Sample( Normal, uv ).xyz * 2.0 - 1.0;
		float3 eye = normalize( float3( dot( i.View, normalize( i.TangentU ) ), -dot( i.View, normalize( i.TangentV ) ), dot( i.View, i.Normal ) ) );
		float facing = dot( eye, bump );
		float3 tint = Gradient.SampleLevel( HologramClamp, float2( facing, facing ), 0 ).rgb;
		bump *= min( facing + 0.1, 1.0 );
		facing = saturate( dot( eye, bump ) );
		float fresnel = saturate( FresnelBias + ( 1.0 - FresnelBias ) * pow( 1.0 - facing, FresnelPower ) );

		float3 light = fresnel * EdgeColor * interference.rgb * base.rgb * GlowAmount * tint;
		// Faded out right at the eye, as the game does within its near plane.
		light *= saturate( 10.0 * ( i.ViewDistance - i.NearPlane ) / 39.37 );

		o.Albedo = 0;
		o.Metalness = 0;
		o.Roughness = 1;
		o.Emission = light * BrightnessScale;
		o.Unlit = true;
		o.Specular = false;
		o.ScreenReflections = false;
		o.Fog = false;
		o.Transmission = 0;
		o.Opacity = 1;
	}

	public float4 Composite( float4 shaded, SurfaceOutput m, SurfaceInput i )
	{
		return float4( m.Emission, 1 );
	}
}
