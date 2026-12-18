using Sandbox;
using Sandbox.Rendering;

namespace CrysisMount.Suit;

/// <summary>
/// The visor misting over, as the game's cloak flow graph drives its condensation setting: the view is bent and
/// greyed through the game's own droplet picture. Put on the camera by the suit while the graph runs.
/// </summary>
[Hide]
public sealed class ScreenMist : BasePostProcess<ScreenMist>
{
	const string DropsFile = "textures/defaults/screencondensation.dds";

	/// <summary>How misted the visor is (the graph's amount), and how much clearer the middle stays.</summary>
	public float Amount { get; set; }
	public float Centre { get; set; } = 5f;

	static Material _material;
	static Texture _drops;
	static bool _dropsTried;

	/// <summary>The droplet picture, read as it is: its red and green bend the view, its alpha says how misted.</summary>
	static Texture Drops()
	{
		if ( _drops is not null || _dropsTried ) return _drops;
		_dropsTried = true;
		var mount = GameMount.Current;
		if ( mount is null ) return null;
		var rgba = mount.ReadPicture( DropsFile, out int width, out int height );
		if ( rgba is null ) return null;
		_drops = Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( "crytek_screen_condensation" ).WithData( rgba ).WithMips().Finish();
		return _drops;
	}

	public override void Render()
	{
		if ( Amount <= 0.001f ) return;
		var drops = Drops();
		if ( drops is null ) return;
		_material ??= Material.FromShader( "shaders/crytek/condensation.shader" );
		Attributes.Set( "MistDrops", drops );
		Attributes.Set( "MistAmount", Amount );
		Attributes.Set( "MistCentre", Centre );
		Attributes.Set( "MistAspect", Screen.Width / System.MathF.Max( 1f, Screen.Height ) );
		// Over the finished picture, under the HUD.
		Blit( BlitMode.WithBackbuffer( _material, Stage.AfterPostProcess, 140, true ), "CrytekCondensation" );
	}
}
