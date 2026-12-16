// crytek/surface: what the Crytek mount makes a material of when the engine's stock shaders lack something the
// installed game's material asks for. Its additions are two. One is shading the colour by the colours kept at
// the vertices of the model, which is how the game darkens the creases of a wall or the foot of a rock. The
// other is depth: a picture of how high each point of the surface stands shifts what is seen as the eye moves,
// so that the gaps between planks or stones seem to lie below them. The rest is there so that a material moved
// onto this shader loses nothing it had: being cut out or seen through, repeats and slide of its picture, a
// fine pattern laid over it, and a glow of its own.
// Written for this mount; it holds nothing of the game's own.
import sbox.surface.v1;

public struct CrytekPaint
{
	public float4 Color : COLOR0;
}

[Features( FeatureSet.Common ), VertexLayout( VertexLayout.Common ), Stream( Stream.Color )]
public struct CrytekSurface : ISurface
{
	typealias Varyings = CrytekPaint;

	[Group( "Rendering" ), Feature, AlphaTest] bool CutOut;
	[Group( "Rendering" ), Feature, Blend( BlendMode.Alpha )] bool SeeThrough;
	[Group( "Rendering" ), Feature, TwoSided] bool BothSides;

	[Group( "Material", 10 ), Opacity, TextureAttribute( "RepresentativeTexture" )] Texture2D Color;
	[Group( "Material", 10 )] Texture2D Normal;
	[Group( "Material", 10 )] Texture2D Roughness;
	[Group( "Material", 10 )] Texture2D Detail;
	[Group( "Material", 10 )] Texture2D Height;
	[Group( "Material", 10, 90 ), Color] float3 TintColor = float3( 1, 1, 1 );
	[Group( "Material", 20 ), Range( 0, 1 )] float Metalness = 0;

	// How much of the shading kept at the vertices is laid on: none at 0, all of it at 1.
	[Group( "Material", 20 ), Range( 0, 1 )] float VertexShade = 1;

	// Where the picture stops counting as solid when it is cut out, and how solid a see-through one is at most.
	[Group( "Rendering", 25 ), Range( 0.01, 0.99 )] float CutAt = 0.5;
	[Group( "Rendering", 25 ), Range( 0, 1 )] float Solidity = 1;

	// The picture's repeats each way, its shift, and how fast it slides.
	[Group( "Laying", 30 )] float2 Repeats = float2( 1, 1 );
	[Group( "Laying", 30 )] float2 Shift = float2( 0, 0 );
	[Group( "Laying", 30 )] float2 Slide = float2( 0, 0 );

	// The fine pattern: how many times it repeats over the picture, and how strongly it shows. None at 0.
	[Group( "Detail", 40 )] float2 DetailRepeats = float2( 1, 1 );
	[Group( "Detail", 40 ), Range( 0, 1 )] float DetailStrength = 0;

	// Light of the material's own: its colour, and how strong. None at 0.
	[Group( "Glow", 50 ), Color] float3 GlowColor = float3( 1, 1, 1 );
	[Group( "Glow", 50 ), Range( 0, 8 )] float GlowStrength = 0;

	// How deep the lowest point of the height picture seems to lie, as a share of one repeat of the picture. None at 0.
	[Group( "Depth", 60 ), Range( 0, 0.1 )] float Depth = 0;

	/// The mesh's colour made linear once per vertex.
	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		values.Color.rgb = SrgbGammaToLinear( values.Color.rgb );
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float2 uv = i.Uv * Repeats + Shift + Slide * i.Time;

		// Depth: the eye's line is followed down into the surface in a few even steps, until it passes under the
		// height the picture gives there; what is drawn is what lies at that point rather than at the surface.
		if ( Depth > 0.0001 )
		{
			float3 eye = float3( dot( i.View, i.TangentU ), dot( i.View, i.TangentV ), max( dot( i.View, i.Normal ), 0.25 ) );
			float2 reach = eye.xy / eye.z * Depth;

			const int Steps = 8;
			float2 step = reach / Steps;
			float level = 1.0;
			float2 at = uv;
			for ( int n = 0; n < Steps; n++ )
			{
				float stands = i.Sample( Height, at ).r;
				if ( stands >= level ) break;
				level -= 1.0 / Steps;
				at -= step;
			}

			uv = at;
		}

		float4 color = i.Sample( Color, uv );
		float3 bump = i.Sample( Normal, uv ).xyz * 2.0 - 1.0;
		float rough = i.Sample( Roughness, uv ).r;

		// The fine pattern is grey where it changes nothing, lighter and darker where it does.
		float3 fine = i.Sample( Detail, uv * DetailRepeats ).rgb;
		float3 base = color.rgb * lerp( float3( 1, 1, 1 ), fine * 2.0, DetailStrength );

		// Only how dark the vertex is counts, not its hue: the game uses the other channels for other things.
		float shade = dot( i.Varyings.Color.rgb, float3( 0.333, 0.333, 0.334 ) );

		o.Albedo = base * TintColor * lerp( 1.0, shade, VertexShade );
		o.Normal = TransformNormal( normalize( bump ), i.Normal, i.TangentU, i.TangentV );
		o.Roughness = rough;
		o.Metalness = Metalness;
		o.AmbientOcclusion = 1.0;
		o.Emission = base * GlowColor * GlowStrength;

		// Cut out: the pass cuts at a line of its own, so the picture's opacity is scaled to bring this material's
		// line onto it. Seen through: as solid as the picture says, and no more than the material allows.
		o.Opacity = 1.0;
		if ( CutOut ) o.Opacity = color.a * i.AlphaReference / max( CutAt, 0.001 );
		if ( SeeThrough ) o.Opacity = color.a * Solidity;
	}
}
