// crytek/reflex: the glass of a reflex sight. Its mark is seen as if far away along the sight: wherever the eye stands
// behind the glass, the mark lies where the sight points, as a collimated sight shows it. The glass itself is clear.
// Written for this mount after how the game's sights look. The mark's picture and how large and bright it is are read
// from the installed game's material files at run time.
import sbox.surface.v1;

[NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekReflex : ISurface
{
	// The mark is laid over what is seen through the glass, so it keeps its own colour against a bright sky.
	[Feature, Blend( BlendMode.Alpha )] bool Glow;
	// The mark: its picture, how many of its widths fit in one unit of slant through the glass, and how bright.
	[Group( "Sight", 10 )] Texture2D Mark;
	[Group( "Sight", 20 ), Range( 1, 400 )] float MarkScale = 80;
	[Group( "Sight", 20 ), Range( 0, 400 )] float MarkBrightness = 160;
	// The mount's own match of the game's brightness to this engine's.
	[Group( "Sight", 20 ), Range( 0, 1 )] float BrightnessScale = 0.1;
	// How much the mark shimmers, as the game's does.
	[Group( "Sight", 20 ), Range( 0, 2 )] float Shimmer = 0.75;

	[Sampler( Filter.Trilinear, Address.Border )] SamplerState MarkClamp;

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		if ( i.VertexTint.a < 0.02 ) o.Coverage = 0.0;

		// The way the eye looks through this point of the glass, against the glass's own lie.
		float3 look = -normalize( i.View );
		float3 n = normalize( i.Normal );
		float3 u = normalize( i.TangentU );
		float3 v = normalize( i.TangentV );
		float across = dot( look, n );
		float2 slant = float2( dot( look, u ), dot( look, v ) ) / max( abs( across ), 0.05 );

		// The mark lies straight along the sight: looked at square on, its middle; the more the look slants, the further out.
		float2 at = 0.5 + slant * MarkScale * 0.5;
		float4 mark = Mark.SampleLevel( MarkClamp, at, 0 );
		if ( any( at < 0.0 ) || any( at > 1.0 ) ) mark = 0;

		float shimmer = 1.0 - Shimmer * 0.15 * ( 0.5 + 0.5 * sin( i.Time * 37.0 + i.ScreenPosition.y * 0.7 ) );
		float3 glow = mark.rgb * mark.a * MarkBrightness * BrightnessScale * shimmer;

		o.Albedo = 0;
		o.Metalness = 0;
		o.Roughness = 1;
		o.Emission = glow;
		o.Unlit = true;
		o.Specular = false;
		o.ScreenReflections = false;
		o.Fog = false;
		o.Transmission = 0;
		o.Opacity = 1;
	}

	// The mark over what is seen through the glass: as solid as it is bright, and no brighter than twice its own colour.
	// The clear glass draws nothing.
	public float4 Composite( float4 shaded, SurfaceOutput m, SurfaceInput i )
	{
		float strength = max( m.Emission.r, max( m.Emission.g, m.Emission.b ) );
		return float4( m.Emission / max( strength, 0.0001 ) * min( strength, 2.0 ), saturate( strength ) );
	}
}
