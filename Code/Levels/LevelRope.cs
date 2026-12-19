using System;
using System.Collections.Generic;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// A rope or cable the level strings between points: drawn as a round line through them, and hanging under its own
/// weight with both ends held, swaying a little in the wind, while someone is near enough to see it move.
/// </summary>
[Title( "Level Rope" ), Category( "Crysis Mount" ), Icon( "cable" )]
public sealed class LevelRope : Component
{
	/// <summary>The points the level gives, about this object, in inches.</summary>
	[Property] public List<Vector3> Points { get; set; } = new();

	/// <summary>How thick, in inches.</summary>
	[Property] public float Radius { get; set; } = 0.6f;

	[Property] public int Sides { get; set; } = 4;

	/// <summary>Pieces the rope is cut into to hang and bend.</summary>
	[Property] public int Pieces { get; set; } = 16;

	/// <summary>The game's material, for its picture and colour.</summary>
	[Property] public string Material { get; set; } = "";

	/// <summary>Whether it hangs loose; a rope the level gives no weight keeps its shape.</summary>
	[Property] public bool Loose { get; set; } = true;

	Vector3[] _now, _before;
	float[] _rest;
	LineRenderer _line;
	float _phase;

	protected override void OnStart()
	{
		if ( Points.Count < 2 || Application.IsDedicatedServer ) return;

		// The rope cut into even pieces along the path the level gives.
		var path = new List<Vector3>();
		float total = 0f;
		for ( int i = 1; i < Points.Count; i++ ) total += Points[i].Distance( Points[i - 1] );
		int count = Math.Clamp( Pieces, Points.Count - 1, 48 ) + 1;
		for ( int k = 0; k < count; k++ ) path.Add( Along( total * k / ( count - 1 ) ) );

		_now = path.ToArray();
		_before = path.ToArray();
		_rest = new float[count - 1];
		for ( int i = 0; i < _rest.Length; i++ ) _rest[i] = _now[i].Distance( _now[i + 1] );
		_phase = Random.Shared.Float( 0f, 10f );

		_line = Components.Create<LineRenderer>();
		_line.UseVectorPoints = true;
		_line.VectorPoints = new List<Vector3>( _now );
		_line.Face = SceneLineObject.FaceMode.Cylinder;
		_line.CylinderSegments = Math.Clamp( Sides, 3, 12 );
		_line.Width = Radius * 2f;
		_line.Lighting = true;
		_line.CastShadows = true;
		_line.Opaque = true;

		var tint = new Color( 0.12f, 0.11f, 0.1f );
		var mount = GameMount.Current;
		if ( mount?.MaterialPicture( Material ) is { } look )
		{
			tint = look.Tint.WithAlpha( 1f );
			var picture = mount.LoadTiles( look.Picture, 1, 1 );
			if ( picture is { Length: > 0 } && picture[0] is not null )
			{
				var texturing = _line.Texturing;
				texturing.Texture = picture[0];
				texturing.WorldSpace = true;
				texturing.UnitsPerTexture = 40f;
				_line.Texturing = texturing;
				tint = Color.White;
			}
		}
		_line.Color = tint;
		_line.UseVectorPoints = true;
	}

	Vector3 Along( float distance )
	{
		for ( int i = 1; i < Points.Count; i++ )
		{
			float piece = Points[i].Distance( Points[i - 1] );
			if ( distance <= piece || i == Points.Count - 1 )
				return Vector3.Lerp( Points[i - 1], Points[i], piece > 0f ? Math.Clamp( distance / piece, 0f, 1f ) : 0f );
			distance -= piece;
		}
		return Points[^1];
	}

	protected override void OnUpdate()
	{
		if ( _now is null || !_line.IsValid() || !Loose ) return;
		var camera = Scene.Camera;
		if ( !camera.IsValid() || camera.WorldPosition.DistanceSquared( WorldPosition ) > 2500f * 2500f ) return;

		float step = MathF.Min( Time.Delta, 1f / 30f );
		var down = WorldTransform.NormalToLocal( Vector3.Down ) * 386f;
		var wind = WorldTransform.NormalToLocal( new Vector3( MathF.Sin( Time.Now * 0.7f + _phase ), MathF.Cos( Time.Now * 0.5f + _phase ), 0f ) ) * 30f;

		// Each point keeps going as it was, pulled down and pushed by the wind; both ends stay held.
		for ( int i = 1; i < _now.Length - 1; i++ )
		{
			var was = _now[i];
			_now[i] += ( _now[i] - _before[i] ) * 0.98f + ( down + wind ) * step * step;
			_before[i] = was;
		}

		// Then each piece is drawn back to its length, a few times over.
		for ( int pass = 0; pass < 8; pass++ )
		{
			for ( int i = 0; i < _rest.Length; i++ )
			{
				var gap = _now[i + 1] - _now[i];
				float length = gap.Length;
				if ( length < 0.0001f ) continue;
				var fix = gap * ( ( length - _rest[i] ) / length );
				bool firstHeld = i == 0, nextHeld = i + 1 == _now.Length - 1;
				if ( firstHeld && nextHeld ) continue;
				if ( firstHeld ) _now[i + 1] -= fix;
				else if ( nextHeld ) _now[i] += fix;
				else { _now[i] += fix * 0.5f; _now[i + 1] -= fix * 0.5f; }
			}
		}

		_line.VectorPoints = new List<Vector3>( _now );
	}
}
