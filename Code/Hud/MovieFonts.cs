using System;
using System.Collections.Concurrent;
using System.Linq;
using CrysisMount.Formats;
using static CrysisMount.Formats.GfxFile;

namespace CrysisMount.Hud;

/// <summary>
/// Finds the letters a movie's text is drawn in. A movie either carries its fonts or takes them from the game's
/// font movies (the language's own HUD font, the shared Agency FB), which keep the outlines of every letter.
/// </summary>
public static class MovieFonts
{
	static readonly ConcurrentDictionary<string, GfxFile> _libraries = new();

	/// <summary>Give the movie the outlines of every font its text fields use, wherever they are kept.</summary>
	public static void Resolve( GfxFile movie, string file )
	{
		foreach ( var text in movie.Texts.Values )
		{
			if ( text.Font < 0 || movie.Lettering.ContainsKey( text.Font ) ) continue;
			var found = Find( movie, file, text.Font, 0 );
			if ( found is not null ) movie.Lettering[text.Font] = found;
		}
	}

	static Font Find( GfxFile movie, string file, int id, int depth )
	{
		if ( depth > 4 ) return null;
		movie.Fonts.TryGetValue( id, out var own );
		if ( own is not null && own.HasOutlines ) return own;

		// Taken from another movie under a name: that movie's font of that name.
		if ( movie.Imports.TryGetValue( id, out var import ) )
		{
			var library = Library( import.File, file );
			if ( library is not null && library.Exports.TryGetValue( import.Name, out var theirs ) )
			{
				var found = Find( library, import.File, theirs, depth + 1 );
				if ( found is not null ) return found;
			}
		}

		// A font kept without its outlines has them in a movie it takes them from, under the same name.
		if ( own is not null )
		{
			foreach ( var (from, _) in movie.Imports.Values.Distinct() )
			{
				var library = Library( from, file );
				if ( library is null ) continue;
				var same = library.Fonts.Values.FirstOrDefault( x => Same( x.Name, own.Name ) && x.HasOutlines );
				if ( same is not null ) return same;
				foreach ( var inner in library.Fonts.Keys )
				{
					var deeper = Find( library, from, inner, depth + 1 );
					if ( deeper is not null && Same( deeper.Name, own.Name ) ) return deeper;
				}
			}
		}

		return null;
	}

	static bool Same( string a, string b ) =>
		string.Equals( a?.Replace( " ", "" ), b?.Replace( " ", "" ), StringComparison.OrdinalIgnoreCase );

	/// <summary>A movie another names, by the file name it gives: beside it, or among the language's files.</summary>
	static GfxFile Library( string named, string from )
	{
		var mount = GameMount.Current;
		if ( mount is null || string.IsNullOrEmpty( named ) ) return null;

		string stem = System.IO.Path.GetFileNameWithoutExtension( named.Replace( '\\', '/' ) ).ToLowerInvariant();
		string folder = System.IO.Path.GetDirectoryName( from ?? "" )?.Replace( '\\', '/' ).ToLowerInvariant() ?? "";
		var path = mount.FilesNamed( stem, ".gfx" )
			.Where( x => System.IO.Path.GetFileNameWithoutExtension( x ).Equals( stem, StringComparison.OrdinalIgnoreCase ) )
			.OrderByDescending( x => x.StartsWith( folder + "/", StringComparison.OrdinalIgnoreCase ) )
			.ThenByDescending( x => x.StartsWith( "languages/", StringComparison.OrdinalIgnoreCase ) )
			.FirstOrDefault();
		if ( path is null ) return null;

		return _libraries.GetOrAdd( path, p =>
		{
			try { return GfxFile.Read( mount.ReadFile( p ) ); }
			catch ( Exception ) { return null; }
		} );
	}
}
