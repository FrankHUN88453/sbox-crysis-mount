// crytek/light_beam: the shaft of light of a projecting lamp, as the game's LightBeam shader draws it (its compiled form
// in the installed game's shader cache: lightbeam@TransformBeamVS and @VolBeamPS). The game cuts the lamp's frustum into
// as many slices as the lamp's nBeamSlicesCount and adds, on each, the lamp's projected picture times its colour times
// its fall-off ( 1 - (distance / radius)^2 ), times, with the material's %NOISE, the engine's volume of noise drifting
// with the clock ( saturate( 2 * noise - 0.25 ) ); slices behind the scene are dropped. Here the same sum is taken along
// the line of sight inside the frustum: the frustum mesh is drawn on both sides, and each pixel adds up the samples
// from where the line of sight enters the cone (or from the eye, inside it) to where it leaves. The lamp's values are read from the level at run time.
import sbox.surface.v1;

public struct CrytekLightBeamVaryings
{
	public float3 Lamp : TEXCOORD6;      // the lamp's place: the mesh's origin, in the world
	public float3 Forward : TEXCOORD7;   // where it shines: the mesh's tangent, in the world
	public float3 Above : TEXCOORD8;     // its up: the mesh's normal, in the world
}

[NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekLightBeam : ISurface
{
	typealias Varyings = CrytekLightBeamVaryings;
	[Feature, Blend( BlendMode.Additive )] bool Glow;
	[Feature, TwoSided] bool BothSides;

	[Sampler( Filter.Bilinear, Address.Clamp )] SamplerState BeamClamp;

	[Group( "Beam", 10 )] Texture2D Projector;   // the lamp's projected picture
	[Group( "Beam", 10 )] Texture2D Noise;       // the engine's volume of noise, as tiles

	[Group( "Beam", 20 ), Color] float3 LightColor = 1;
	[Group( "Beam", 30 )] float TanHalfFov = 0.36;
	[Group( "Beam", 30 )] float NearPlane = 0;     // world units
	[Group( "Beam", 30 )] float Radius = 400;      // world units
	[Group( "Beam", 30 )] float Noisy = 0;
	// The mount's own match of the game's brightness range to this engine's.
	[Group( "Beam", 40 ), Range( 0, 8 )] float BrightnessScale = 1;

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
		float a = Noise.SampleLevel( BeamClamp, tile0 + inside, 0 ).r;
		float b = Noise.SampleLevel( BeamClamp, tile1 + inside, 0 ).r;
		return lerp( a, b, t );
	}

	// One slice's light at a world point.
	float3 Slice( float3 lamp, float3 forward, float3 right, float3 up, float3 p, float time )
	{
		float3 d = p - lamp;
		float along = dot( d, forward );
		if ( along <= max( NearPlane, 0.01 ) ) return 0;
		float2 across = float2( dot( d, right ), dot( d, up ) ) / ( along * TanHalfFov );
		if ( any( abs( across ) > 1.0 ) ) return 0;
		float2 uv = across * float2( 0.5, -0.5 ) + 0.5;
		float3 picture = Projector.SampleLevel( BeamClamp, uv, 0 ).rgb;
		float r = length( d ) / Radius;
		float falloff = max( 1.0 - r * r, 0.0 );
		float noise = 1.0;
		if ( Noisy > 0.5 )
		{
			// The game's noise coordinates, in its metres and axes (scene x is the game's y, scene y its -x).
			float3 g = float3( -p.y, p.x, p.z ) / 39.37;
			float3 tc = float3( g.x * 0.05 + time * 0.1, g.y * 0.05 + time * 0.15, g.z * 0.1 + time * 0.05 );
			noise = saturate( Volume( tc ) * 2.0 - 0.25 );
		}
		return picture * falloff * noise;
	}

	bool Inside( float3 lamp, float3 forward, float3 right, float3 up, float3 p )
	{
		float3 d = p - lamp;
		float along = dot( d, forward );
		// The pyramid the level builds round the cone: out to 1.02 of the reach, 1.05 of the cone's width.
		if ( along <= 0 || along > Radius * 1.021 ) return false;
		float2 across = float2( dot( d, right ), dot( d, up ) ) / ( along * TanHalfFov );
		return all( abs( across ) <= 1.051 );
	}

	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		values.Lamp = v.ObjectOrigin;
		values.Forward = v.TangentU;
		values.Above = v.Normal;
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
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

	public float4 Shade<L : ISurfaceLighting>( SurfaceInput<Varyings> i, L lighting, inout SurfaceOutput o )
	{
		Evaluate( i, o );
		float3 lamp = i.Varyings.Lamp;
		float3 forward = normalize( i.Varyings.Forward );
		float3 up = normalize( i.Varyings.Above - forward * dot( i.Varyings.Above, forward ) );
		float3 right = cross( up, forward );
		float3 eye = i.Camera;
		float3 toFace = i.Position - eye;
		float face = length( toFace );
		float3 ray = toFace / max( face, 0.001 );

		// The scene's depth is not handed to these surfaces, so what stands in the beam is left to the depth test: the
		// pyramid is drawn on both sides, and of its faces each pixel keeps the one that matters. Seen from outside, the
		// face where the line of sight enters the cone, summed from there out to the lamp's reach; from inside, the face
		// where it leaves, summed from the eye to there.
		bool eyeInside = Inside( lamp, forward, right, up, eye );
		bool entering = Inside( lamp, forward, right, up, i.Position + ray * 2.0 );
		if ( eyeInside == entering ) return float4( 0, 0, 0, 1 );

		float3 oc = eye - lamp;
		float b = dot( oc, ray );
		float c = dot( oc, oc ) - Radius * Radius;
		float h = b * b - c;
		if ( h <= 0 ) return float4( 0, 0, 0, 1 );
		h = sqrt( h );
		float start = eyeInside ? 0.0 : max( face, -b - h );
		float end = eyeInside ? min( face, -b + h ) : -b + h;
		if ( end <= start ) return float4( 0, 0, 0, 1 );

		// The game's slices cross the frustum's depth, as many as the lamp says; each is worth 1 / slices of the
		// whole, so the sum comes to the integral over the path in units of the lamp's radius.
		const int steps = 32;
		float step = ( end - start ) / steps;
		float jitter = frac( dot( i.ScreenUv * 1000.0, float2( 0.0671, 0.583 ) ) * 52.98 );
		float3 sum = 0;
		[loop] for ( int k = 0; k < steps; k++ )
		{
			float3 p = eye + ray * ( start + ( k + jitter ) * step );
			sum += Slice( lamp, forward, right, up, p, i.Time );
		}
		float3 color = sum * ( step / Radius ) * LightColor * BrightnessScale;
		return float4( color, 1 );
	}
}
