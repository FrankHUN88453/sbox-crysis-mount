using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CrysisMount.Formats;

namespace CrysisMount.Characters;

/// <summary>
/// What a character of the installed game is made of: a body file and the things put on it - a head, eyes,
/// a helmet, pouches - as its character definition (.cdf) lists them.
/// </summary>
public sealed class CharacterDefinition
{
	public sealed class Attachment
	{
		public string Name, Type, BoneName, Binding, Material;
		/// <summary>Where it sits on the character standing at rest, in the game's units.</summary>
		public System.Numerics.Vector3 Position;
		public System.Numerics.Quaternion Rotation = System.Numerics.Quaternion.Identity;

		/// <summary>A whole skinned part that bends with the body, such as a head or a pair of hands.</summary>
		public bool Skin => string.Equals( Type, "CA_SKIN", StringComparison.OrdinalIgnoreCase );

		/// <summary>Held at a point of the body's surface rather than by a bone.</summary>
		public bool Face => string.Equals( Type, "CA_FACE", StringComparison.OrdinalIgnoreCase );
	}

	public string File;
	public string Model, Material;
	public List<Attachment> Attachments { get; } = new();

	public static CharacterDefinition Read( GameMount host, string file, int depth = 0 )
	{
		var root = XmlNode.Parse( host.ReadFile( file ) );
		var model = root?.Descendants( "Model" ).FirstOrDefault();
		if ( model is null || string.IsNullOrEmpty( model.Get( "File" ) ) ) return null;

		var definition = new CharacterDefinition
		{
			File = PakFile.Normalize( file ),
			Model = PakFile.Normalize( model.Get( "File" ) ),
			Material = NullIfEmpty( model.Get( "Material" ) ),
		};

		foreach ( var node in root.Descendants( "Attachment" ) )
		{
			string binding = node.Get( "Binding" );
			if ( string.IsNullOrWhiteSpace( binding ) ) continue;

			var attachment = new Attachment
			{
				Name = node.Get( "AName", "" ),
				Type = node.Get( "Type", "CA_BONE" ),
				BoneName = node.Get( "BoneName", "" ),
				Binding = PakFile.Normalize( binding ),
				Material = NullIfEmpty( node.Get( "Material" ) ),
				Position = Vector( node.Get( "Position" ) ),
			};

			// Written w first.
			var q = Numbers( node.Get( "Rotation" ) );
			if ( q.Length == 4 ) attachment.Rotation = System.Numerics.Quaternion.Normalize( new System.Numerics.Quaternion( q[1], q[2], q[3], q[0] ) );

			// A worn part can itself be a definition: its body is the part, and what it lists comes with it.
			if ( attachment.Skin && attachment.Binding.EndsWith( ".cdf" ) && depth < 3 && Read( host, attachment.Binding, depth + 1 ) is { } inner )
			{
				attachment.Binding = inner.Model;
				attachment.Material ??= inner.Material;
				definition.Attachments.Add( attachment );
				definition.Attachments.AddRange( inner.Attachments );
				continue;
			}

			if ( attachment.Binding.EndsWith( ".cdf" ) ) continue;
			definition.Attachments.Add( attachment );
		}

		return definition;
	}

	/// <summary>Whether the installed game has the body a definition is built on: some name files the game no longer ships.</summary>
	public static bool Usable( GameMount host, string file )
	{
		var data = host.ReadFile( file );
		if ( data is null ) return false;
		string text = System.Text.Encoding.UTF8.GetString( data );
		int at = text.IndexOf( "File=\"", StringComparison.OrdinalIgnoreCase );
		if ( at < 0 ) return false;
		at += 6;
		int end = text.IndexOf( '"', at );
		return end > at && host.FileExists( text[at..end] );
	}

	static string NullIfEmpty( string value ) => string.IsNullOrWhiteSpace( value ) ? null : value;

	static float[] Numbers( string text ) => string.IsNullOrEmpty( text ) ? Array.Empty<float>()
		: text.Split( ',' ).Select( x => float.TryParse( x, NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 0f ).ToArray();

	static System.Numerics.Vector3 Vector( string text )
	{
		var n = Numbers( text );
		return n.Length == 3 ? new System.Numerics.Vector3( n[0], n[1], n[2] ) : default;
	}
}
