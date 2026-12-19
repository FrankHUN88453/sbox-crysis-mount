// crytek/scope_blur: the blur the game lays over the view while a weapon is zoomed. Where the zoom mode's mask is
// white the scene is blurred by the mode's amount, where it is black it stays sharp: the edges of an iron sight's
// view, and all around an assault scope's tube.
// Written for this mount after what the game's zoom modes ask for; the mask and the amount are read from the
// installed game's weapon files at run time.
import sbox.post.v1;

public struct CrytekScopeBlur : IPostProcess
{
	[Attribute( "ColorBuffer" ), Srgb] Texture2D BlurScene;
	Texture2D BlurMask;
	float BlurAmount = 1;
	float BlurFade = 1;
	float BlurAspect = 1;

	public float4 Shade( PostInput i )
	{
		float4 sharp = i.Scene( i.Uv );
		// The mask is laid over the screen by its height and kept round; to either side past it the view is blurred.
		float2 at = float2( 0.5 + ( i.Uv.x - 0.5 ) * BlurAspect, i.Uv.y );
		float mask = saturate( BlurMask.SampleLevel( g_sBilinearClamp, at, 0 ).r ) * BlurFade;
		float level = mask * clamp( BlurAmount, 0, 3 ) * 2.5;
		float3 soft = BlurScene.SampleLevel( g_sTrilinearClamp, i.Uv, level ).rgb;
		return float4( lerp( sharp.rgb, soft, saturate( mask * 1.5 ) ), sharp.a );
	}
}
