using Sandbox;
using Sandbox.Rendering;

namespace CrysisMount.Weapons;

/// <summary>
/// The blur the game lays over the view while a weapon is zoomed, through the zoom mode's own mask: sharp where the
/// mask is black, blurred by the mode's amount where it is white. Put on the camera by the weapon in hand.
/// </summary>
[Hide]
public sealed class ScopeBlur : BasePostProcess<ScopeBlur>
{
	/// <summary>The game file the mask was read from, and the mask.</summary>
	public string MaskFile { get; set; }
	public Texture Mask { get; set; }

	/// <summary>How much the game blurs, and how far raised the weapon is (the blur comes in with it).</summary>
	public float Amount { get; set; } = 1f;
	public float Fade { get; set; } = 1f;

	static Material _material;

	public override void Render()
	{
		if ( Mask is null || Fade <= 0.01f ) return;
		_material ??= Material.FromShader( "shaders/crytek/scope_blur.shader" );
		Attributes.Set( "BlurMask", Mask );
		Attributes.Set( "BlurAmount", Amount );
		Attributes.Set( "BlurFade", Fade );
		// Over the finished picture, under the HUD.
		Blit( BlitMode.WithBackbuffer( _material, Stage.AfterPostProcess, 150, true ), "CrytekScopeBlur" );
	}
}
