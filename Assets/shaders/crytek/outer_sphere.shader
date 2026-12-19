// crytek/outer_sphere: the shell of cloud around the alien sphere, as the game's Fx_OuterSphere shader draws it (its
// compiled form in the installed game's shader cache: fx_outersphere@OuterSphereVS and @OuterSpherePS). The engine's
// volume of noise is read twice in the shell's own space: once drifting upwards with the clock, and once still, pushed
// along the line of sight by how the drifting read falls on the red ramp of the game's outer_sphere picture. Their sum,
// through the blue ramp of the same picture, blends the material's smoke colours. The colour is lit by the sun, a lobe
// of scattered sunlight round the way away from it, and the sky from above over the ground colour from below. Within
// half its thickness of the eye it thins away. Its pictures and values are read from the game's files at run time.
//
// This engine takes no volume textures in a material: the game's 128-deep volume comes laid out as 128 tiles of a flat
// picture, each with a one-texel border wrapped from its far side, and is read here slice by slice.
import sbox.surface.v1;

public struct CrytekOuterSphereVaryings
{
	public float3 Spot;     // the game's object space, in metres (x forward, y left)
	public float3 Facing;   // world: the mesh's own normal, not turned to the viewer
}

[NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekOuterSphere : ISurface
{
	typealias Varyings = CrytekOuterSphereVaryings;

	[Feature, Blend( BlendMode.Alpha )] bool Thins;

	[Sampler( Filter.Bilinear, Address.Clamp )] SamplerState OuterClamp;

	[Group( "Outer Sphere", 10 )] Texture2D Noise;     // the volume, as tiles
	[Group( "Outer Sphere", 10 )] Texture2D Ramps;     // outer_sphere: red and blue ramps

	[Group( "Outer Sphere", 20 ), Color] float3 MaterialColor = 1;
	[Group( "Outer Sphere", 20 ), Color] float3 PuffBeginColor = float3( 0.22, 0.27, 0.29 );
	[Group( "Outer Sphere", 20 ), Color] float3 PuffEndColor = float3( 0.86, 0.89, 0.91 );
	[Group( "Outer Sphere", 20 ), Color] float3 GroundColor = float3( 0.62, 0.65, 0.64 );
	[Group( "Outer Sphere", 30 )] float OffsetBump = 0.5;
	[Group( "Outer Sphere", 30 )] float SurfaceThickness = 50;
	[Group( "Outer Sphere", 30 )] float PuffBias = 1.25;
	[Group( "Outer Sphere", 30 )] float PuffPow = 1;
	[Group( "Outer Sphere", 30 )] float FinalMultiplier = 1;
	[Group( "Outer Sphere", 30 )] float SunScattering = 32;
	[Group( "Outer Sphere", 30 )] float SunMultiplier = 1;
	[Group( "Outer Sphere", 30 )] float Tiling = 1.5;
	[Group( "Outer Sphere", 30 )] float SpeedMultiplier = 1;
	// The mount's own match of the game's brightness range to this engine's.
	[Group( "Outer Sphere", 40 ), Range( 0, 8 )] float BrightnessScale = 1;

	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		// The scene's axes and inches back to the game's: scene x is the game's y, scene y its -x.
		values.Spot = float3( -v.ObjectPosition.y, v.ObjectPosition.x, v.ObjectPosition.z ) / 39.37;
		values.Facing = v.Normal;
	}

	// The volume at p, wrapping every unit, from its tiles: 16 across, 8 down, 130 texels each with the border.
	float Volume( float3 p )
	{
		float3 f = frac( p );
		float z = f.z * 128.0 - 0.5;
		float below = floor( z );
		float t = z - below;
		float s0 = fmod( below + 128.0, 128.0 );
		float s1 = fmod( below + 129.0, 128.0 );
		float2 inside = ( 1.0 + f.xy * 128.0 ) / float2( 2080.0, 1040.0 );
		float2 tile0 = float2( fmod( s0, 16.0 ), floor( s0 / 16.0 ) ) * 130.0 / float2( 2080.0, 1040.0 );
		float2 tile1 = float2( fmod( s1, 16.0 ), floor( s1 / 16.0 ) ) * 130.0 / float2( 2080.0, 1040.0 );
		float a = Noise.SampleLevel( OuterClamp, tile0 + inside, 0 ).r;
		float b = Noise.SampleLevel( OuterClamp, tile1 + inside, 0 ).r;
		return lerp( a, b, t );
	}

	float3 Smoke( SurfaceInput<Varyings> i )
	{
		// The vertex stage's coordinates: the drifting read and, twice as fine, the still one.
		float drift = frac( 0.2 * i.Time * SpeedMultiplier );
		float3 still = i.Varyings.Spot * Tiling * 0.002;
		float3 moving = still + float3( 0, 0, drift );

		float first = Volume( moving );
		float push = ( Ramps.SampleLevel( OuterClamp, float2( first, first ), 0 ).r * 2.0 - 1.0 ) * OffsetBump;
		float3 eye = normalize( i.Position - i.Camera );
		float3 along = float3( -eye.y, eye.x, eye.z );
		float second = Volume( 2.0 * still + along * push );

		float puff = ( first + second ) * PuffBias * 0.25;
		float blend = saturate( Ramps.SampleLevel( OuterClamp, float2( puff, 0.1 * PuffPow ), 0 ).b * 2.0 - 1.0 );
		return lerp( PuffBeginColor, PuffEndColor, blend );
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		o.Albedo = Smoke( i );
		o.Metalness = 0;
		o.Roughness = 1;
		o.Unlit = true;
		o.Specular = false;
		o.ScreenReflections = false;
		o.Transmission = 0;
		// Thinned within half its thickness of the eye.
		o.Opacity = saturate( 2.0 * ( i.ViewDistance / 39.37 ) / max( SurfaceThickness, 0.001 ) );
	}

	public float4 Shade<L : ISurfaceLighting>( SurfaceInput<Varyings> i, L lighting, inout SurfaceOutput o )
	{
		Evaluate( i, o );
		float3 normal = normalize( i.Varyings.Facing );
		float3 toSun = -i.SunDirection;
		float3 eye = normalize( i.Position - i.Camera );

		float scatter = pow( saturate( dot( eye, -toSun ) ), SunScattering ) * SunMultiplier + saturate( dot( normal, toSun ) );
		float3 sky = lighting.Environment( float3( 0, 0, 1 ), 1.0 );
		float3 light = scatter * i.SunColor + sky * lerp( GroundColor, 1.0, saturate( normal.z ) );
		float3 color = o.Albedo * light * FinalMultiplier * MaterialColor * BrightnessScale;
		if ( lighting.FogEnabled() ) color = lighting.Fog( color );
		return float4( color, o.Opacity );
	}
}
