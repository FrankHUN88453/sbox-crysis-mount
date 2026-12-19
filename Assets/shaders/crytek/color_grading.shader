// crytek/color_grading: a level's own colour filters, as the game's ColorGrading pass applies them (its compiled form in
// the installed game's shader cache: posteffectsgame@CombineColorGradingWithColorChartPS, which bakes the same steps into
// a colour table). In order: Levels (input black and white points, gamma, output black and white points, on 0..255);
// the photo filter, an overlay of the filter colour weighed by the luminance times its density; the colour matrix
// (saturation, contrast and brightness); and selective colour, which moves cyan, magenta, yellow and black by the level's
// amounts, as much as the colour lies near the chosen colour. The values are read from the level's time of day.
import sbox.post.v1;

public struct CrytekColorGrading : IPostProcess
{
	[Attribute( "ColorBuffer" ), Srgb] Texture2D GradeScene;
	float4 GradeLevels = float4( 0, 1, 255, 0 );   // min input, gamma, max input, min output
	float GradeMaxOutput = 255;
	float4 GradeFilter = float4( 0, 0, 0, 0 );     // photo filter colour, density
	float4 GradeRow0 = float4( 1, 0, 0, 0 );
	float4 GradeRow1 = float4( 0, 1, 0, 0 );
	float4 GradeRow2 = float4( 0, 0, 1, 0 );
	float3 GradeSelectColor = float3( 0, 0, 0 );
	float4 GradeSelect = float4( 0, 0, 0, 0 );     // cyans, magentas, yellows, blacks (-1..1)

	public float4 Shade( PostInput i )
	{
		float3 c = GradeScene.SampleLevel( g_sPointClamp, i.Uv, 0 ).rgb;

		// Levels.
		float3 l = max( ( c * 255.0 - GradeLevels.x ) / max( GradeLevels.z - GradeLevels.x, 0.001 ), 0.0 );
		l = pow( l, 1.0 / max( GradeLevels.y, 0.001 ) );
		l = l * ( GradeMaxOutput - GradeLevels.w ) + GradeLevels.w;
		c = l / 255.0;

		// Photo filter.
		float lum = dot( c, float3( 0.2126, 0.7152, 0.0722 ) );
		float high = saturate( lum - 0.5 ) * 2.0;
		float low = saturate( lum * 2.0 );
		float3 tinted = high * ( 1.0 - low * GradeFilter.rgb ) + low * GradeFilter.rgb;
		c = lerp( c, tinted, saturate( lum * GradeFilter.w ) );

		// Colour matrix.
		float4 c4 = float4( c, 1 );
		float3 m = float3( dot( c4, GradeRow0 ), dot( c4, GradeRow1 ), dot( c4, GradeRow2 ) );

		// Selective colour.
		float3 cmy = 1.0 - m;
		float k = saturate( min( cmy.x, min( cmy.y, cmy.z ) ) );
		float4 cmyk = float4( saturate( ( cmy - k ) / max( 1.0 - k, 0.0001 ) ), k );
		float4 moved = clamp( cmyk + GradeSelect, -1.0, 1.0 ) - cmyk;
		float near = max( 1.0 - length( m - GradeSelectColor ), 0.0 );
		cmyk += near * moved;
		float3 back = 1.0 - min( cmyk.rgb * ( 1.0 - cmyk.a ) + cmyk.a, 1.0 );
		float3 graded = saturate( m + near * ( back - m ) );
		return float4( graded, 1 );
	}
}
