using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CrysisMount.Formats;

/// <summary>
/// A forgiving, attribute-only XML reader for the game's material and item definitions.
/// Text content, comments and processing instructions are skipped.
/// </summary>
public sealed class XmlNode
{
	public string Name = string.Empty;
	public Dictionary<string, string> Attributes { get; } = new( StringComparer.OrdinalIgnoreCase );
	public List<XmlNode> Children { get; } = new();

	public string Get( string attribute, string fallback = null ) =>
		Attributes.TryGetValue( attribute, out var value ) ? value : fallback;

	public float GetFloat( string attribute, float fallback = 0f ) =>
		Attributes.TryGetValue( attribute, out var value ) && float.TryParse( value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : fallback;

	public int GetInt( string attribute, int fallback = 0 ) => (int)GetFloat( attribute, fallback );

	public XmlNode Child( string name )
	{
		foreach ( var child in Children )
			if ( string.Equals( child.Name, name, StringComparison.OrdinalIgnoreCase ) ) return child;
		return null;
	}

	public IEnumerable<XmlNode> ChildrenNamed( string name )
	{
		foreach ( var child in Children )
			if ( string.Equals( child.Name, name, StringComparison.OrdinalIgnoreCase ) ) yield return child;
	}

	/// <summary>
	/// Every descendant with this element name, depth first.
	/// </summary>
	public IEnumerable<XmlNode> Descendants( string name )
	{
		foreach ( var child in Children )
		{
			if ( string.Equals( child.Name, name, StringComparison.OrdinalIgnoreCase ) ) yield return child;
			foreach ( var deeper in child.Descendants( name ) ) yield return deeper;
		}
	}

	/// <summary>
	/// The item scripts write most values as &lt;param name="x" value="y"/&gt;.
	/// </summary>
	public string Param( string name, string fallback = null )
	{
		foreach ( var child in Children )
		{
			if ( !string.Equals( child.Name, "param", StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( string.Equals( child.Get( "name" ), name, StringComparison.OrdinalIgnoreCase ) ) return child.Get( "value", fallback );
		}

		return fallback;
	}

	public float ParamFloat( string name, float fallback = 0f ) =>
		float.TryParse( Param( name ), NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : fallback;

	public static XmlNode Parse( byte[] data )
	{
		if ( data is null ) return null;
		int skip = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
		return Parse( Encoding.UTF8.GetString( data, skip, data.Length - skip ) );
	}

	public static XmlNode Parse( string text )
	{
		if ( string.IsNullOrEmpty( text ) ) return null;

		var root = new XmlNode { Name = "#document" };
		var stack = new Stack<XmlNode>();
		stack.Push( root );

		int i = 0, n = text.Length;
		while ( i < n )
		{
			int open = text.IndexOf( '<', i );
			if ( open < 0 ) break;
			i = open + 1;
			if ( i >= n ) break;

			if ( text[i] == '!' )
			{
				if ( string.CompareOrdinal( text, i, "!--", 0, 3 ) == 0 )
				{
					int end = text.IndexOf( "-->", i, StringComparison.Ordinal );
					i = end < 0 ? n : end + 3;
				}
				else
				{
					int end = text.IndexOf( '>', i );
					i = end < 0 ? n : end + 1;
				}
				continue;
			}

			if ( text[i] == '?' )
			{
				int end = text.IndexOf( "?>", i, StringComparison.Ordinal );
				i = end < 0 ? n : end + 2;
				continue;
			}

			if ( text[i] == '/' )
			{
				int end = text.IndexOf( '>', i );
				i = end < 0 ? n : end + 1;
				if ( stack.Count > 1 ) stack.Pop();
				continue;
			}

			int nameStart = i;
			while ( i < n && !char.IsWhiteSpace( text[i] ) && text[i] != '>' && text[i] != '/' ) i++;
			var node = new XmlNode { Name = text.Substring( nameStart, i - nameStart ) };
			stack.Peek().Children.Add( node );

			bool selfClosed = false;
			while ( i < n )
			{
				while ( i < n && char.IsWhiteSpace( text[i] ) ) i++;
				if ( i >= n ) break;

				if ( text[i] == '>' ) { i++; break; }
				if ( text[i] == '/' ) { selfClosed = true; i++; continue; }

				int keyStart = i;
				while ( i < n && text[i] != '=' && text[i] != '>' && text[i] != '/' && !char.IsWhiteSpace( text[i] ) ) i++;
				string key = text.Substring( keyStart, i - keyStart );
				while ( i < n && char.IsWhiteSpace( text[i] ) ) i++;
				if ( i >= n || text[i] != '=' )
				{
					if ( key.Length == 0 ) i++;
					continue;
				}

				i++;
				while ( i < n && char.IsWhiteSpace( text[i] ) ) i++;
				if ( i >= n ) break;

				char quote = text[i];
				if ( quote != '"' && quote != '\'' ) continue;
				int valueStart = ++i;
				while ( i < n && text[i] != quote ) i++;
				string value = text.Substring( valueStart, Math.Max( 0, i - valueStart ) );
				if ( i < n ) i++;

				if ( key.Length > 0 ) node.Attributes[key] = Unescape( value );
			}

			if ( !selfClosed ) stack.Push( node );
		}

		return root.Children.Count == 1 ? root.Children[0] : root;
	}

	static string Unescape( string value )
	{
		if ( value.IndexOf( '&' ) < 0 ) return value;
		return value.Replace( "&quot;", "\"" ).Replace( "&apos;", "'" ).Replace( "&lt;", "<" ).Replace( "&gt;", ">" ).Replace( "&amp;", "&" );
	}
}
