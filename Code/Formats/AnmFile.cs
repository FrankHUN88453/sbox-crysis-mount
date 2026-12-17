using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CrysisMount.Formats;

// System.Numerics rather than the engine's own types: this is file data, not scene data.
using System.Numerics;

/// <summary>
/// Reader for an animation of a model built from parts (.anm, beside a .cga): how each named part of the model is
/// turned and moved over time, as the game's tools wrote it. Vehicles keep their rotors, doors, landing gear, wings,
/// steering wheels and recoiling barrels in these.
/// </summary>
public sealed class AnmFile
{
	/// <summary>One part of the model the animation moves, by the name the model gives it.</summary>
	public sealed class Track
	{
		public string Node;

		/// <summary>How the part sits when it is not moved: turned in its parent's terms, and where, in the file's units (centimetres).</summary>
		public Quaternion RestRotation = Quaternion.Identity;
		public Vector3 RestPosition;

		public float[] RotationTimes;
		public Quaternion[] Rotations;
		/// <summary>For turns kept as relative steps: the turn of each step, so a key that comes round to where it started still turns all the way.</summary>
		public Vector3[] StepAxes;
		public float[] StepAngles;

		public float[] PositionTimes;
		public Vector3[] Positions;

		public bool Turns => Rotations is { Length: > 0 };
		public bool Moves => Positions is { Length: > 0 };
	}

	public List<Track> Tracks { get; } = new();

	/// <summary>Where the animation starts and ends, in seconds on the file's own clock.</summary>
	public float Start { get; private set; }
	public float End { get; private set; }
	public float Duration => MathF.Max( 0f, End - Start );

	const uint ChunkController = 0xCCCC000D;
	const uint ChunkTiming = 0xCCCC000E;
	const uint ChunkNode = 0xCCCC000B;

	// The kinds of key track the game's tools write.
	const int Linear3 = 3, LinearQ = 4, Bezier3 = 6, BezierQ = 7, Tcb3 = 9, TcbQ = 10;

	readonly byte[] _data;

	public AnmFile( byte[] data )
	{
		_data = data;
		if ( data.Length < 24 || Encoding.ASCII.GetString( data, 0, 6 ) != "CryTek" ) throw new InvalidDataException( "Not a CryTek chunk file" );

		uint version = BitConverter.ToUInt32( data, 12 );
		int table = I32( 16 );
		int count = I32( table );
		int entrySize = version == 0x744 ? 16 : 20;
		if ( count < 0 || table + 4 + (long)count * entrySize > data.Length ) throw new InvalidDataException( "Bad chunk table" );

		var controllers = new Dictionary<int, (int Type, int Keys, int At)>();
		var nodes = new List<(string Name, Quaternion Resting, Vector3 RestAt, int Position, int Rotation)>();
		float secondsPerTick = 1f / 4800f;
		int ticksPerFrame = 160, startFrame = 0, endFrame = 0;

		for ( int i = 0; i < count; i++ )
		{
			int e = table + 4 + i * entrySize;
			uint type = BitConverter.ToUInt32( data, e );
			int at = I32( e + 8 ), id = I32( e + 12 );
			if ( at <= 0 || at >= data.Length ) continue;

			// Each chunk's data opens with a copy of its table entry.
			int p = at + 16;
			switch ( type )
			{
				case ChunkTiming:
					secondsPerTick = F32( p );
					ticksPerFrame = I32( p + 4 );
					startFrame = I32( p + 8 + 32 );
					endFrame = I32( p + 8 + 36 );
					break;

				case ChunkNode:
				{
					string name = Text( p, 64 );
					// Past the name: the object, parent, child count and material, two flags, the 4x4 matrix.
					int q = p + 64 + 16 + 4 + 64;
					var restAt = new Vector3( F32( q ), F32( q + 4 ), F32( q + 8 ) );
					var rest = new Quaternion( F32( q + 12 ), F32( q + 16 ), F32( q + 20 ), F32( q + 24 ) );
					int position = I32( q + 40 ), rotation = I32( q + 44 );
					nodes.Add( (name, rest, restAt, position, rotation) );
					break;
				}

				case ChunkController:
					controllers[id] = (I32( p ), I32( p + 4 ), p + 16);
					break;
			}
		}

		if ( secondsPerTick <= 0f || secondsPerTick > 1f ) secondsPerTick = 1f / 4800f;
		if ( ticksPerFrame <= 0 ) ticksPerFrame = 160;
		Start = startFrame * ticksPerFrame * secondsPerTick;
		End = endFrame * ticksPerFrame * secondsPerTick;

		foreach ( var node in nodes )
		{
			var track = new Track { Node = node.Name, RestRotation = Normal( node.Resting ), RestPosition = node.RestAt };
			if ( controllers.TryGetValue( node.Rotation, out var turn ) ) ReadRotations( track, turn.Type, turn.Keys, turn.At, secondsPerTick );
			if ( controllers.TryGetValue( node.Position, out var move ) ) ReadPositions( track, move.Type, move.Keys, move.At, secondsPerTick );
			if ( track.Turns || track.Moves ) Tracks.Add( track );
		}

		// A file with no range of its own runs from its first key to its last.
		if ( End <= Start )
		{
			float first = float.MaxValue, last = 0f;
			foreach ( var track in Tracks )
			{
				foreach ( var times in new[] { track.RotationTimes, track.PositionTimes } )
				{
					if ( times is not { Length: > 0 } ) continue;
					first = MathF.Min( first, times[0] );
					last = MathF.Max( last, times[^1] );
				}
			}
			Start = first == float.MaxValue ? 0f : first;
			End = MathF.Max( Start, last );
		}
	}

	int I32( int offset ) => offset + 4 <= _data.Length ? BitConverter.ToInt32( _data, offset ) : 0;
	float F32( int offset ) => offset + 4 <= _data.Length ? BitConverter.ToSingle( _data, offset ) : 0f;

	string Text( int offset, int max )
	{
		int end = offset;
		int limit = Math.Min( _data.Length, offset + max );
		while ( end < limit && _data[end] != 0 ) end++;
		return Encoding.ASCII.GetString( _data, offset, end - offset );
	}

	static Quaternion Normal( Quaternion q )
	{
		float length = q.Length();
		return length > 1e-6f ? Quaternion.Multiply( q, 1f / length ) : Quaternion.Identity;
	}

	void ReadRotations( Track track, int type, int keys, int at, float secondsPerTick )
	{
		int size = type switch { TcbQ => 40, LinearQ => 20, BezierQ => 20, _ => 0 };
		if ( size == 0 || keys <= 0 || at + keys * size > _data.Length ) return;

		track.RotationTimes = new float[keys];
		track.Rotations = new Quaternion[keys];
		if ( type == TcbQ )
		{
			track.StepAxes = new Vector3[keys];
			track.StepAngles = new float[keys];
		}

		var whole = Quaternion.Identity;
		for ( int k = 0; k < keys; k++ )
		{
			int p = at + k * size;
			track.RotationTimes[k] = I32( p ) * secondsPerTick;

			if ( type == TcbQ )
			{
				// The first key is the turn itself; each one after it is a further turn from the one before, as an
				// axis and an angle that may go round more than once.
				var axis = new Vector3( F32( p + 4 ), F32( p + 8 ), F32( p + 12 ) );
				float angle = F32( p + 16 );
				if ( axis.LengthSquared() < 1e-8f ) { axis = Vector3.UnitZ; angle = 0f; }
				axis = Vector3.Normalize( axis );
				track.StepAxes[k] = axis;
				track.StepAngles[k] = angle;

				var step = Quaternion.CreateFromAxisAngle( axis, angle );
				whole = k == 0 ? step : Normal( whole * step );
				track.Rotations[k] = whole;
			}
			else
			{
				track.Rotations[k] = Normal( new Quaternion( F32( p + 4 ), F32( p + 8 ), F32( p + 12 ), F32( p + 16 ) ) );
			}
		}
	}

	void ReadPositions( Track track, int type, int keys, int at, float secondsPerTick )
	{
		// Where a key keeps its value: after the time, and for a curve after the handle that leads into it.
		(int size, int value) = type switch { Tcb3 => (36, 4), Linear3 => (16, 4), Bezier3 => (40, 16), _ => (0, 0) };
		if ( size == 0 || keys <= 0 || at + keys * size > _data.Length ) return;

		track.PositionTimes = new float[keys];
		track.Positions = new Vector3[keys];
		for ( int k = 0; k < keys; k++ )
		{
			int p = at + k * size;
			track.PositionTimes[k] = I32( p ) * secondsPerTick;
			track.Positions[k] = new Vector3( F32( p + value ), F32( p + value + 4 ), F32( p + value + 8 ) );
		}
	}

	static int Segment( float[] times, float t, out float share )
	{
		share = 0f;
		if ( t <= times[0] ) return 0;
		if ( t >= times[^1] ) { share = 1f; return Math.Max( 0, times.Length - 2 ); }

		int k = 0;
		while ( k + 1 < times.Length && times[k + 1] <= t ) k++;
		float span = times[k + 1] - times[k];
		share = span > 1e-6f ? ( t - times[k] ) / span : 1f;
		return k;
	}

	/// <summary>How the part is turned at a time on the file's clock, in its parent's terms.</summary>
	public static Quaternion RotationAt( Track track, float t )
	{
		var times = track.RotationTimes;
		if ( times.Length == 1 ) return track.Rotations[0];
		if ( t <= times[0] ) return track.Rotations[0];
		if ( t >= times[^1] ) return track.Rotations[^1];

		int k = Segment( times, t, out float share );
		if ( track.StepAxes is not null )
		{
			// Part way through a step: as far round its own axis as the time has come, so a full turn is a full turn.
			var part = Quaternion.CreateFromAxisAngle( track.StepAxes[k + 1], track.StepAngles[k + 1] * share );
			return Normal( track.Rotations[k] * part );
		}

		return Quaternion.Slerp( track.Rotations[k], track.Rotations[k + 1], share );
	}

	/// <summary>Where the part is at a time on the file's clock, in its parent's terms and the file's units.</summary>
	public static Vector3 PositionAt( Track track, float t )
	{
		var times = track.PositionTimes;
		if ( times.Length == 1 || t <= times[0] ) return track.Positions[0];
		if ( t >= times[^1] ) return track.Positions[^1];

		int k = Segment( times, t, out float share );
		return Vector3.Lerp( track.Positions[k], track.Positions[k + 1], share );
	}
}
