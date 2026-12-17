using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CrysisMount.Hud;

/// <summary>
/// The words the game shows for its text keys, read from its English text tables (spreadsheets kept as xml):
/// the key in one cell, the words in the next.
/// </summary>
public static class GameTexts
{
	static Dictionary<string, string> _texts;
	static readonly object _lock = new();

	static readonly string[] Tables = { "languages/game_text_messages.xml", "languages/ui_text_messages.xml" };

	/// <summary>What the game shows for one of its keys (without the leading @); null when it has none.</summary>
	public static string Find( string key )
	{
		if ( string.IsNullOrEmpty( key ) ) return null;
		if ( key.StartsWith( '@' ) ) key = key[1..];

		lock ( _lock )
		{
			if ( _texts is null )
			{
				var mount = GameMount.Current;
				if ( mount is null ) return null;

				_texts = new( StringComparer.OrdinalIgnoreCase );
				foreach ( var file in Tables )
				{
					var data = mount.ReadFile( file );
					if ( data is null ) continue;
					var table = System.Text.Encoding.UTF8.GetString( data );
					foreach ( Match row in Regex.Matches( table, @"<Row\b.*?</Row>", RegexOptions.Singleline ) )
					{
						var cells = Regex.Matches( row.Value, @"<Data[^>]*>(.*?)</Data>", RegexOptions.Singleline );
						if ( cells.Count < 2 ) continue;
						_texts.TryAdd( cells[0].Groups[1].Value.Trim(), System.Net.WebUtility.HtmlDecode( Regex.Replace( cells[1].Groups[1].Value, "<[^>]+>", "" ).Trim() ) );
					}
				}
			}
		}

		return _texts.TryGetValue( key, out var text ) && text.Length > 0 ? text : null;
	}
}
