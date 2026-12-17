// crytek/lens: the front glass of a scope, as the game draws it. The glass is solid: what it shows is the scene behind
// it, shrunk or grown about the middle of the screen as the scope's own scale says and moved by its centre, bent by the
// glass's relief and tinted by its colour; towards the rim the mirrored sky takes over. All of it is then laid on the
// glass's own picture (its coating) and dimmed where the scene seen through is dark.
// Written for this mount after the game's own scope shader. The pictures and every amount are read from the installed
// game's material files at run time.
import sbox.surface.v1;

[NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "bWantsFBCopyTexture" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekLens : ISurface
{
	[Feature, Blend( BlendMode.Alpha )] bool Window;
	[Engine( EngineResource.FrameBufferCopy )] Texture2D LensFrameBuffer;
	[Sampler( Filter.Trilinear, Address.Clamp )] SamplerState LensClamp;

	[Group( "Lens", 10 )] Texture2D Coating;
	[Group( "Lens", 10 )] Texture2D Relief;
	[Group( "Lens", 10 )] Texture2D Sky;

	[Group( "Lens", 20 ), Color] float3 GlassColor = float3( 1, 1, 1 );
	[Group( "Lens", 20 ), Color] float3 LensColor = float3( 1, 1, 1 );
	[Group( "Lens", 20 ), Range( 0, 1 )] float Mirroring = 0.85;
	[Group( "Lens", 20 ), Range( 0, 1 )] float SeeThrough = 1;
	[Group( "Lens", 20 ), Range( 0, 1 )] float RimBias = 0.7;
	[Group( "Lens", 20 ), Range( 0, 2 )] float Bending = 0.1;
	[Group( "Lens", 20 ), Range( -1, 1 )] float CenterX = 0;
	[Group( "Lens", 20 ), Range( -1, 1 )] float CenterY = 0;
	[Group( "Lens", 20 ), Range( 0.05, 10 )] float Scale = 1;
	// The game lights its mirrored sky by the colour of its own sky; this engine's sky is matched by this much.
	[Group( "Lens", 30 ), Range( 0, 2 )] float SkyLight = 1;

	float4 Behind( SurfaceInput i, float2 screen )
	{
		screen = clamp( screen, 0.001, 0.999 );
		return LensFrameBuffer.SampleLevel( LensClamp, screen * i.FrameBufferUvScale, 0 );
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		if ( i.VertexTint.a < 0.02 ) o.Coverage = 0.0;

		// The glass's facing, bent by its relief.
		float2 relief = i.Sample( Relief, i.Uv ).xy * 2.0 - 1.0;
		float3 n = normalize( relief.x * normalize( i.TangentU ) + relief.y * normalize( i.TangentV ) + sqrt( saturate( 1.0 - dot( relief, relief ) ) ) * normalize( i.Normal ) );

		float3 eye = normalize( i.View );
		float facing = dot( eye, n );
		float rim = 1.0 - saturate( facing );

		// The mirrored sky: looked up straight by the way the eye bounces off the glass.
		float2 bounce = eye.xy - n.xy * 2.0 * facing;
		float3 sky = i.Sample( Sky, bounce ).rgb * GlassColor * Mirroring * SkyLight;

		// The scene through the glass: about the middle of the screen at the scope's scale, moved by its centre.
		float2 at = i.ScreenUv + n.xy * Bending;
		at = ( at - 0.5 ) * Scale + 0.5 + float2( CenterX, CenterY ) / Scale;
		float4 seen = Behind( i, at );
		// The engine copies only around what asks for the copy; a look past that falls back on what lies right behind.
		if ( seen.a < 0.5 ) seen = Behind( i, i.ScreenUv );
		float3 through = seen.rgb * SeeThrough;
		float dim = saturate( dot( through, 0.33 ) + 0.2 );

		float fresnel = RimBias + ( 1.0 - RimBias ) * pow( rim, 5.0 );
		float3 glass = lerp( through * LensColor, sky * 4.0, fresnel );
		glass *= i.Sample( Coating, i.Uv ).rgb * dim;

		o.Albedo = 0;
		o.Metalness = 0;
		o.Roughness = 1;
		o.Emission = glass;
		o.Unlit = true;
		o.Specular = false;
		o.ScreenReflections = false;
		o.Fog = false;
		o.Transmission = 0;
		o.Opacity = 1;
	}

	public float4 Composite( float4 shaded, SurfaceOutput m, SurfaceInput i )
	{
		return float4( m.Emission, m.Opacity );
	}
}
