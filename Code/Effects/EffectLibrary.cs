using System;
using System.Collections.Generic;
using System.Globalization;
using CrysisMount.Formats;

namespace CrysisMount.Effects;

/// <summary>
/// A number an effect file gives as a base value, how much of it is random, and how it changes over a particle's life.
/// </summary>
public struct Varying
{
	public float Base;
	public float Random;
	public (float Time, float Value)[] Life;

	public float Low => Base * ( 1f - Math.Clamp( Random, 0f, 1f ) );
}

/// <summary>
/// One emitter of an effect as the game's files describe it, with the emitters nested under it.
/// Lengths are in metres and times in seconds, as in the file.
/// </summary>
public sealed class EffectLayer
{
	public string Name;
	public bool Enabled = true;
	/// <summary>Shown only under water (the bubbles of a blast in the sea); the game leaves it out in the air.</summary>
	public bool OnlyUnderwater;
	/// <summary>Made where its parent's particles land (a splash, a spreading slick), not where the effect starts.</summary>
	public bool OnLanding;
	/// <summary>Laid flat on the ground where it lands, as a pool of oil.</summary>
	public bool OnGround;
	public bool Continuous;
	public bool Additive;
	public bool Relative;
	public float Count = 1f;
	public float EmitterLife;
	public float SpawnDelay;
	public Varying Life = new() { Base = 1f };
	public Varying Size = new() { Base = 1f };
	public Varying Speed;
	public Varying Alpha = new() { Base = 1f };
	public float Stretch;
	public float Gravity;
	public float Drag;
	public float EmitAngle;
	public float RandomAngle;
	public float RandomSpin;
	public float Offset;

	public Color Tint = Color.White;
	public (float Time, Color Value)[] TintLife;

	public string Texture;
	public string Geometry;
	public int TilesAcross = 1, TilesDown = 1, FirstTile, Variants = 1, Frames = 1;
	public float FrameRate;

	public List<EffectLayer> Children = new();

	public bool Draws => Enabled && ( Texture is not null || Geometry is not null );
}

/// <summary>
/// One of the game's particle library files: every effect in it, by name.
/// </summary>
public sealed class EffectLibrary
{
	readonly Dictionary<string, EffectLayer> _effects = new( StringComparer.OrdinalIgnoreCase );

	public EffectLibrary( XmlNode root )
	{
		if ( root is null ) return;

		foreach ( var node in root.ChildrenNamed( "Particles" ) )
		{
			var layer = Read( node );
			if ( layer.Name is not null ) _effects[layer.Name] = layer;
		}
	}

	public EffectLayer Find( string name ) => _effects.TryGetValue( name, out var layer ) ? layer : null;

	static EffectLayer Read( XmlNode node )
	{
		var layer = new EffectLayer { Name = node.Get( "Name" ) };
		var p = node.Child( "Params" );
		if ( p is not null )
		{
			layer.Enabled = p.Get( "Enabled", "true" ) != "false";
			layer.Continuous = p.Get( "Continuous" ) == "true";
			layer.OnLanding = p.Get( "SecondGeneration" ) == "true" && p.Get( "SpawnOnParentCollision" ) == "true";
			layer.OnGround = string.Equals( p.Get( "Facing" ), "Terrain", StringComparison.OrdinalIgnoreCase );
			// Rings laid on the water's surface ("Facing" water) need water there too.
			layer.OnlyUnderwater = string.Equals( p.Get( "VisibleUnderwater" ), "If_True", StringComparison.OrdinalIgnoreCase )
				|| string.Equals( p.Get( "Facing" ), "Water", StringComparison.OrdinalIgnoreCase );
			layer.Additive = string.Equals( p.Get( "BlendType" ), "Additive", StringComparison.OrdinalIgnoreCase );
			layer.Relative = p.Get( "MoveRelEmitter" ) == "true";
			layer.Count = Number( First( p.Get( "Count" ) ), 1f );
			layer.EmitterLife = Number( First( p.Get( "EmitterLifeTime" ) ), 0f );
			layer.SpawnDelay = Number( First( p.Get( "SpawnDelay" ) ), 0f );
			layer.Life = Vary( p.Get( "ParticleLifeTime" ), 1f );
			layer.Size = Vary( p.Get( "Size" ), 1f );
			layer.Speed = Vary( p.Get( "Speed" ), 0f );
			layer.Alpha = Vary( p.Get( "Alpha" ), 1f );
			layer.Stretch = Number( First( p.Get( "Stretch" ) ), 0f );
			layer.Gravity = Number( First( p.Get( "GravityScale" ) ), 0f );
			layer.Drag = Number( First( p.Get( "AirResistance" ) ), 0f );
			layer.Offset = Number( First( p.Get( "PositionOffset" ) ), 0f );

			var angle = Split( p.Get( "EmitAngle" ) ?? "", ',' );
			layer.EmitAngle = Number( Part( angle, 0 ), 0f ) + Number( Part( angle, 1 ), 0f ) * Math.Max( 1f, Number( Part( angle, 0 ), 0f ) );

			// Angles are pitch, roll about the view axis, yaw: the middle one is what turns a flat sprite.
			layer.RandomAngle = Number( Part( Split( p.Get( "RandomAngles" ) ?? "", ',' ), 1 ), 0f );
			layer.RandomSpin = Number( Part( Split( p.Get( "RandomRotationRate" ) ?? "", ',' ), 1 ), 0f );

			ReadTint( p.Get( "Color" ), layer );

			string texture = p.Get( "Texture" );
			if ( !string.IsNullOrWhiteSpace( texture ) ) layer.Texture = texture;
			string geometry = p.Get( "Geometry" );
			if ( !string.IsNullOrWhiteSpace( geometry ) ) layer.Geometry = geometry;

			// Tiles across and down, the first one used, how many to pick from at random,
			// then how many frames of animation follow each and how fast they play.
			var tiling = Split( p.Get( "TextureTiling" ) ?? "", ',' );
			layer.TilesAcross = Math.Max( 1, (int)Number( Part( tiling, 0 ), 1f ) );
			layer.TilesDown = Math.Max( 1, (int)Number( Part( tiling, 1 ), 1f ) );
			layer.FirstTile = Math.Max( 0, (int)Number( Part( tiling, 2 ), 0f ) );
			layer.Variants = Math.Max( 1, (int)Number( Part( tiling, 3 ), 1f ) );
			layer.Frames = Math.Max( 1, (int)Number( Part( tiling, 4 ), 1f ) );
			layer.FrameRate = Number( Part( tiling, 5 ), 0f );
		}

		var children = node.Child( "Childs" );
		if ( children is not null )
		{
			foreach ( var child in children.ChildrenNamed( "Particles" ) )
				layer.Children.Add( Read( child ) );
		}

		return layer;
	}

	/// <summary>"base,random,over the emitter's life,(time,value;time,value...)" - any part may be left out.</summary>
	static Varying Vary( string text, float fallback )
	{
		var value = new Varying { Base = fallback };
		if ( string.IsNullOrEmpty( text ) ) return value;

		var parts = Split( text, ',' );
		value.Base = Number( Part( parts, 0 ), fallback );
		value.Random = Number( Part( parts, 1 ), 0f );

		string curve = Unwrap( Part( parts, 3 ) );
		if ( curve is not null )
		{
			var keys = Split( curve, ';' );
			value.Life = new (float, float)[keys.Count];
			for ( int i = 0; i < keys.Count; i++ )
			{
				var key = Split( keys[i], ',' );
				value.Life[i] = (Number( Part( key, 0 ), 0f ), Number( Part( key, 1 ), 0f ));
			}
		}

		return value;
	}

	static void ReadTint( string text, EffectLayer layer )
	{
		if ( string.IsNullOrEmpty( text ) ) return;

		var parts = Split( text, ',' );
		layer.Tint = Colour( Part( parts, 0 ), 1f );

		string curve = Unwrap( Part( parts, 3 ) );
		if ( curve is null ) return;

		var keys = Split( curve, ';' );
		layer.TintLife = new (float, Color)[keys.Count];
		for ( int i = 0; i < keys.Count; i++ )
		{
			var key = Split( keys[i], ',' );
			layer.TintLife[i] = (Number( Part( key, 0 ), 0f ), Colour( Part( key, 1 ), 0f ));
		}
	}

	static Color Colour( string text, float fallback )
	{
		string inner = Unwrap( text );
		if ( inner is null )
		{
			float grey = Number( text, fallback );
			return new Color( grey, grey, grey );
		}

		var channels = Split( inner, ',' );
		return new Color( Number( Part( channels, 0 ), fallback ), Number( Part( channels, 1 ), fallback ), Number( Part( channels, 2 ), fallback ) );
	}

	static string First( string text ) => text is null ? null : Part( Split( text, ',' ), 0 );

	static string Part( List<string> parts, int index ) => index < parts.Count ? parts[index] : null;

	static string Unwrap( string text )
	{
		if ( text is null ) return null;
		text = text.Trim();
		return text.Length >= 2 && text[0] == '(' && text[^1] == ')' ? text[1..^1] : null;
	}

	static float Number( string text, float fallback ) =>
		!string.IsNullOrWhiteSpace( text ) && float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : fallback;

	/// <summary>Split at a separator, leaving anything inside brackets whole.</summary>
	static List<string> Split( string text, char separator )
	{
		var parts = new List<string>();
		int depth = 0, start = 0;
		for ( int i = 0; i < text.Length; i++ )
		{
			char c = text[i];
			if ( c == '(' ) depth++;
			else if ( c == ')' ) depth--;
			else if ( c == separator && depth == 0 )
			{
				parts.Add( text[start..i] );
				start = i + 1;
			}
		}

		parts.Add( text[start..] );
		return parts;
	}
}
