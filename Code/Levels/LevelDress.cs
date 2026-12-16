using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// A level can dress a thing in another material than its own: the same rock grey on one beach, coral on another.
/// The material is made from the game's files when the object starts, since it is not something a prefab can carry.
/// </summary>
[Title( "Level Dress" ), Category( "Crysis Mount" ), Icon( "format_paint" )]
public sealed class LevelDress : Component
{
	/// <summary>The game's model file the object shows.</summary>
	[Property] public string File { get; set; } = "";

	/// <summary>The game's material it wears instead of its own.</summary>
	[Property] public string Material { get; set; } = "";

	protected override void OnStart()
	{
		var mount = GameMount.Current;
		var renderer = Components.Get<ModelRenderer>();
		if ( mount is null || !renderer.IsValid() || string.IsNullOrEmpty( Material ) ) return;

		var dress = mount.LoadMaterial( File, Material, 0 );
		if ( dress is not null ) renderer.MaterialOverride = dress;
	}
}
