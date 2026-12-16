using System;
using System.Linq;
using Sandbox;

namespace CrysisMount.Suit;

/// <summary>
/// Dresses the arms that hold a weapon for the suit mode in use. The installed game keeps a material file
/// for the arms in each of its suit states; this picks the one that goes with the mode and puts it on.
/// Without a suit the arms keep the materials their model came with.
/// </summary>
[Title( "Arms Look" ), Category( "Crysis Mount" ), Icon( "back_hand" )]
public sealed class ArmsLook : Component
{
	/// <summary>The arm model's file in the game, whose material files stand beside it.</summary>
	[Property] public string File { get; set; } = "";

	int _worn = -1;

	/// <summary>Which of the game's arm materials goes with a mode: the ending of the file's name.</summary>
	static string EndingFor( SuitMode mode ) => mode switch
	{
		SuitMode.Dash => "_speed",
		SuitMode.Force => "_strength",
		SuitMode.Veil => "_cloak",
		_ => "",
	};

	protected override void OnUpdate()
	{
		var suit = ExoSuit.Of( GameObject );
		int wanted = suit.IsValid() ? (int)suit.Mode : -1;
		if ( wanted == _worn ) return;
		_worn = wanted;

		var renderer = Components.Get<SkinnedModelRenderer>();
		var mount = GameMount.Current;
		if ( !renderer.IsValid() || mount is null || File.Length < 5 ) return;

		string ending = wanted < 0 ? "" : EndingFor( (SuitMode)wanted );
		string dress = File[..^4] + ending;
		bool own = ending.Length == 0 || !mount.FileExists( dress + ".mtl" );

		var materials = renderer.Model.Materials.ToList();
		for ( int i = 0; i < materials.Count; i++ )
		{
			if ( own )
			{
				renderer.Materials.SetOverride( i, null );
				continue;
			}

			// The model's own materials carry which part of the arms they dress as the number after the '#'.
			string name = materials[i]?.Name ?? "";
			int mark = name.LastIndexOf( '#' );
			int part = mark >= 0 && int.TryParse( name[( mark + 1 )..].Split( '.' )[0], out int found ) ? found : i;
			renderer.Materials.SetOverride( i, mount.LoadMaterial( File, dress, part ) );
		}
	}
}
