using Sandbox;
using Sandbox.Rendering;

namespace CrysisMount.Levels;

/// <summary>
/// A level's own colour filters, from its time of day (Levels, the photo filter, saturation, contrast and brightness,
/// selective colour), kept on the level and laid over the view of whichever camera is drawing while the level is there.
/// </summary>
[Hide]
public sealed class LevelFilters : Component
{
	/// <summary>Levels: input black point, gamma, input white point, output black point (0..255); and output white point.</summary>
	[Property] public Vector4 Levels { get; set; } = new( 0f, 1f, 255f, 0f );
	[Property] public float MaxOutput { get; set; } = 255f;
	/// <summary>The photo filter's colour and density.</summary>
	[Property] public Vector4 PhotoFilter { get; set; }
	/// <summary>Saturation, contrast and brightness as one colour matrix, row by row (with the offset in w).</summary>
	[Property] public Vector4 Row0 { get; set; } = new( 1f, 0f, 0f, 0f );
	[Property] public Vector4 Row1 { get; set; } = new( 0f, 1f, 0f, 0f );
	[Property] public Vector4 Row2 { get; set; } = new( 0f, 0f, 1f, 0f );
	/// <summary>Selective colour: the colour chosen, and how far cyan, magenta, yellow and black move near it (-1..1).</summary>
	[Property] public Vector3 SelectColor { get; set; }
	[Property] public Vector4 Select { get; set; }

	LevelGrading _laid;

	protected override void OnUpdate()
	{
		var camera = Scene.Camera;
		if ( camera is null ) return;
		if ( !_laid.IsValid() || _laid.GameObject != camera.GameObject )
		{
			if ( _laid.IsValid() ) _laid.Destroy();
			_laid = camera.GameObject.Components.GetOrCreate<LevelGrading>();
			_laid.Flags |= ComponentFlags.NotSaved;
		}
		_laid.Filters = this;
	}

	protected override void OnDisabled()
	{
		if ( _laid.IsValid() ) _laid.Destroy();
		_laid = null;
	}
}

/// <summary>The pass that lays a level's colour filters over the camera's view, with the game's own steps.</summary>
[Hide]
public sealed class LevelGrading : BasePostProcess<LevelGrading>
{
	internal LevelFilters Filters { get; set; }

	static Material _material;

	public override void Render()
	{
		var f = Filters;
		if ( !f.IsValid() || !f.Active ) return;
		_material ??= Material.FromShader( "shaders/crytek/color_grading.shader" );
		Attributes.Set( "GradeLevels", f.Levels );
		Attributes.Set( "GradeMaxOutput", f.MaxOutput );
		Attributes.Set( "GradeFilter", f.PhotoFilter );
		Attributes.Set( "GradeRow0", f.Row0 );
		Attributes.Set( "GradeRow1", f.Row1 );
		Attributes.Set( "GradeRow2", f.Row2 );
		Attributes.Set( "GradeSelectColor", f.SelectColor );
		Attributes.Set( "GradeSelect", f.Select );
		// Over the finished picture, before the suit's own screen effects and the HUD.
		Blit( BlitMode.WithBackbuffer( _material, Stage.AfterPostProcess, 100, true ), "CrytekColorGrading" );
	}
}
