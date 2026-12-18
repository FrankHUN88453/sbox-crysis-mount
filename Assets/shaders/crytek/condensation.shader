// crytek/condensation: the visor misting over as the suit cloaks. The game's own droplet picture
// (textures/defaults/screencondensation.dds) bends the view through its drops and greys it where it is misted;
// the middle of the view stays clearer by the graph's centre amount.
// Written for this mount after what the game's cloak flow graph asks for; the picture and the amounts are read
// from the installed game's files at run time.
import sbox.post.v1;

public struct CrytekCondensation : IPostProcess
{
	[Attribute( "ColorBuffer" ), Srgb] Texture2D MistScene;
	Texture2D MistDrops;
	float MistAmount = 0;
	float MistCentre = 5;
	float MistAspect = 1.7;

	public float4 Shade( PostInput i )
	{
		float2 uv = i.Uv;
		float2 tile = float2( uv.x * MistAspect, uv.y ) * 2.0;
		float4 drop = MistDrops.SampleLevel( g_sTrilinearWrap, tile, 0 );

		float2 fromMiddle = uv - 0.5;
		float edge = saturate( dot( fromMiddle, fromMiddle ) * MistCentre );
		float mist = saturate( MistAmount ) * drop.a * lerp( 0.35, 1.0, edge );

		float2 bend = ( drop.rg * 2.0 - 1.0 ) * 0.035 * mist;
		float3 seen = MistScene.SampleLevel( g_sTrilinearClamp, uv + bend, mist * 4.0 ).rgb;
		float3 grey = lerp( seen, dot( seen, float3( 0.3, 0.59, 0.11 ) ).xxx * 1.15 + 0.06, mist * 0.55 );
		return float4( grey, 1 );
	}
}
