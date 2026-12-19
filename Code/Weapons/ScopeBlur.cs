using System;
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
	public Texture Mask
	{
		get => _mask;
		set { _mask = value; Clear = SharpRadius( value ); }
	}
	Texture _mask;

	/// <summary>
	/// How far the mask's sharp round reaches from the middle, as a share of the mask's height: the blur starts
	/// there. The mask is laid over the screen round, by its height, so a scope looked through can be made to fill it.
	/// </summary>
	public float Clear { get; private set; } = 0.35f;

	/// <summary>Kept round across a wide screen while a scope is looked through, so the scope can ring it.</summary>
	public bool Round { get; set; }

	static float SharpRadius( Texture mask )
	{
		if ( mask is null ) return 0.35f;
		try
		{
			var pixels = mask.GetPixels( 0 );
			int w = mask.Width, h = mask.Height, row = h / 2;
			if ( pixels is null || pixels.Length < w * h ) return 0.35f;
			// Where the blur starts to be seen: a fifth of the way to the mask's full white at its rim, between pixels.
			float edge = pixels[row * w + w - 1].r * 0.2f;
			for ( int x = w / 2 + 1; x < w; x++ )
			{
				float was = pixels[row * w + x - 1].r, now = pixels[row * w + x].r;
				if ( now < edge ) continue;
				float between = now > was ? ( edge - was ) / ( now - was ) : 0f;
				return ( x - 1 + between - w * 0.5f + 0.5f ) / h;
			}
		}
		catch { }
		return 0.35f;
	}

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
		Attributes.Set( "BlurAspect", Round ? Screen.Width / MathF.Max( 1f, Screen.Height ) : 1f );
		// Over the finished picture, under the HUD.
		Blit( BlitMode.WithBackbuffer( _material, Stage.AfterPostProcess, 150, true ), "CrytekScopeBlur" );
	}
}
