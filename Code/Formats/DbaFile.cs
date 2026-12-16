using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CrysisMount.Formats;

// System.Numerics vectors rather than the engine's: this is file data, not scene data.
using System.Numerics;

/// <summary>
/// Reader for an animation database (.dba): the key tracks of many animations packed into one file.
/// Each animation moves bones by controller id, which a skeleton's bones carry too.
/// </summary>
public sealed class DbaFile
{
	public sealed class Track
	{
		public int PositionTimes = -1, Positions = -1, RotationTimes = -1, Rotations = -1;
	}

	public sealed class Animation
	{
		public string Name;
		public int Start, End;
		public float SecondsPerFrame = 1f / 30f;
		public Dictionary<uint, Track> Tracks = new();

		public float Duration => Math.Max( 0, End - Start ) * SecondsPerFrame;
	}

	public Dictionary<string, Animation> Animations { get; } = new( StringComparer.OrdinalIgnoreCase );

	readonly byte[] _data;
	int _tracks;
	int[] _timeLength, _timeOffset, _timeFormat;
	int[] _posLength, _posOffset;
	int[] _rotLength, _rotOffset, _rotFormat;
	readonly Dictionary<int, float[]> _times = new();

	const int MotionParamsSize = 132;

	public DbaFile( byte[] data )
	{
		_data = data;
		if ( data.Length < 64 || Encoding.ASCII.GetString( data, 0, 6 ) != "CryTek" ) throw new InvalidDataException( "Not a CryTek chunk file" );

		uint version = BitConverter.ToUInt32( data, 12 );
		int table = I32( 16 );
		int count = I32( table );
		int entrySize = version == 0x744 ? 16 : 20;

		for ( int i = 0; i < count; i++ )
		{
			int p = table + 4 + i * entrySize;
			if ( BitConverter.ToUInt32( data, p ) == 0xCCCC000D && BitConverter.ToUInt32( data, p + 4 ) == 0x905 )
			{
				ReadController( I32( p + 8 ) + 16 );
				return;
			}
		}
	}

	int I32( int offset ) => BitConverter.ToInt32( _data, offset );
	int U16( int offset ) => BitConverter.ToUInt16( _data, offset );
	float F32( int offset ) => BitConverter.ToSingle( _data, offset );

	void ReadController( int p )
	{
		int positions = I32( p ), rotations = I32( p + 4 ), times = I32( p + 8 ), animations = I32( p + 12 );
		p += 16;

		int[] Lengths( int n ) { var a = new int[n]; for ( int i = 0; i < n; i++ ) a[i] = U16( p + i * 2 ); p += n * 2; return a; }
		int[] Offsets( int n ) { var a = new int[n]; for ( int i = 0; i < n; i++ ) a[i] = I32( p + i * 4 ); p += n * 4; return a; }

		// Tracks are sorted by how they are stored; a table of counts per storage kind says which is which.
		int[] Formats( int n, int kinds )
		{
			var a = new int[n];
			int index = 0;
			for ( int kind = 0; kind < kinds; kind++ )
			{
				int number = I32( p + kind * 4 );
				for ( int i = 0; i < number && index < n; i++ ) a[index++] = kind;
			}
			p += kinds * 4;
			return a;
		}

		_timeLength = Lengths( times );
		_timeFormat = Formats( times, 7 );
		_posLength = Lengths( positions );
		p += 9 * 4;
		_rotLength = Lengths( rotations );
		_rotFormat = Formats( rotations, 9 );
		_timeOffset = Offsets( times );
		_posOffset = Offsets( positions );
		_rotOffset = Offsets( rotations );

		int length = I32( p );
		p += 4;
		p = (p + 3) & ~3;
		_tracks = p;
		p += length;

		for ( int i = 0; i < animations && p + 2 < _data.Length; i++ )
		{
			int nameLength = U16( p );
			p += 2;
			if ( p + nameLength + MotionParamsSize + 4 > _data.Length ) break;
			var animation = new Animation { Name = Encoding.ASCII.GetString( _data, p, nameLength ).Replace( '\\', '/' ).ToLowerInvariant() };
			p += nameLength;

			int ticksPerFrame = I32( p + 8 );
			float secondsPerTick = F32( p + 12 );
			animation.Start = I32( p + 16 );
			animation.End = I32( p + 20 );
			if ( ticksPerFrame > 0 && secondsPerTick > 0f ) animation.SecondsPerFrame = ticksPerFrame * secondsPerTick;
			p += MotionParamsSize;

			int footBytes = U16( p );
			p += 2 + footBytes;

			int controllers = U16( p );
			p += 2;
			for ( int c = 0; c < controllers && p + 20 <= _data.Length; c++, p += 20 )
			{
				animation.Tracks[BitConverter.ToUInt32( _data, p )] = new Track
				{
					PositionTimes = Index( I32( p + 4 ), times ),
					Positions = Index( I32( p + 8 ), positions ),
					RotationTimes = Index( I32( p + 12 ), times ),
					Rotations = Index( I32( p + 16 ), rotations ),
				};
			}

			Animations[animation.Name] = animation;
		}
	}

	static int Index( int value, int count ) => (uint)value < (uint)count ? value : -1;

	/// <summary>The frame numbers of a time track's keys.</summary>
	float[] Times( int track )
	{
		if ( _times.TryGetValue( track, out var known ) ) return known;

		int p = _tracks + _timeOffset[track];
		int length = _timeLength[track];
		float[] times;

		switch ( _timeFormat[track] )
		{
			case 0:
				times = new float[length];
				for ( int i = 0; i < length; i++ ) times[i] = F32( p + i * 4 );
				break;
			case 1:
				times = new float[length];
				for ( int i = 0; i < length; i++ ) times[i] = U16( p + i * 2 );
				break;
			case 2:
				times = new float[length];
				for ( int i = 0; i < length; i++ ) times[i] = _data[p + i];
				break;
			case 6:
			{
				// First frame, last frame, key count, then one bit per frame that has a key.
				int start = U16( p ), end = U16( p + 2 );
				var list = new List<float>();
				for ( int frame = start; frame <= end; frame++ )
				{
					int bit = frame - start;
					int word = p + 6 + (bit >> 4) * 2;
					if ( word + 2 > _data.Length ) break;
					if ( (U16( word ) & (1 << (bit & 15))) != 0 ) list.Add( frame );
				}
				times = list.ToArray();
				break;
			}
			default:
				times = new float[] { 0f };
				break;
		}

		_times[track] = times;
		return times;
	}

	static void Bracket( float[] times, float frame, int keys, out int a, out int b, out float t )
	{
		int count = Math.Min( times.Length, keys );
		a = b = 0;
		t = 0f;
		if ( count <= 1 ) return;

		if ( frame <= times[0] ) return;
		if ( frame >= times[count - 1] ) { a = b = count - 1; return; }

		int low = 0, high = count - 1;
		while ( high - low > 1 )
		{
			int mid = (low + high) / 2;
			if ( times[mid] <= frame ) low = mid; else high = mid;
		}

		a = low;
		b = high;
		float span = times[high] - times[low];
		t = span > 0f ? (frame - times[low]) / span : 0f;
	}

	/// <summary>
	/// A bone's place relative to its parent at a frame of an animation. False for a part the animation leaves alone.
	/// </summary>
	public bool Sample( Animation animation, uint controller, float frame, ref Vector3 position, ref Quaternion rotation )
	{
		if ( !animation.Tracks.TryGetValue( controller, out var track ) ) return false;

		if ( track.Positions >= 0 && _posLength[track.Positions] > 0 )
		{
			int keys = _posLength[track.Positions];
			var times = track.PositionTimes >= 0 ? Times( track.PositionTimes ) : Array.Empty<float>();
			Bracket( times, frame, keys, out int a, out int b, out float t );
			var first = Position( track.Positions, Math.Min( a, keys - 1 ) );
			position = a == b ? first : Vector3.Lerp( first, Position( track.Positions, Math.Min( b, keys - 1 ) ), t );
		}

		if ( track.Rotations >= 0 && _rotLength[track.Rotations] > 0 )
		{
			int keys = _rotLength[track.Rotations];
			var times = track.RotationTimes >= 0 ? Times( track.RotationTimes ) : Array.Empty<float>();
			Bracket( times, frame, keys, out int a, out int b, out float t );
			var first = Rotation( track.Rotations, Math.Min( a, keys - 1 ) );
			rotation = a == b ? first : Quaternion.Normalize( Quaternion.Slerp( first, Rotation( track.Rotations, Math.Min( b, keys - 1 ) ), t ) );
		}

		return true;
	}

	Vector3 Position( int track, int key )
	{
		int p = _tracks + _posOffset[track] + Math.Max( 0, key ) * 12;
		return new Vector3( F32( p ), F32( p + 4 ), F32( p + 8 ) );
	}

	Quaternion Rotation( int track, int key )
	{
		int p = _tracks + _rotOffset[track];
		key = Math.Max( 0, key );
		Span<float> c = stackalloc float[4];

		switch ( _rotFormat[track] )
		{
			case 5:
			{
				// 48 bits: which component was dropped, then the other three at 15 bits each.
				p += key * 6;
				ulong value = (ulong)U16( p ) | ((ulong)U16( p + 2 ) << 16) | ((ulong)U16( p + 4 ) << 32);
				int dropped = (int)(value >> 46);
				float sum = 0f;
				int shift = 0;
				for ( int i = 0; i < 4; i++ )
				{
					if ( i == dropped ) continue;
					c[i] = ((value >> shift) & 0x7FFF) / 23170f - 0.70710678f;
					sum += c[i] * c[i];
					shift += 15;
				}
				c[dropped] = MathF.Sqrt( Math.Max( 0f, 1f - sum ) );
				break;
			}
			case 8:
			{
				// 64 bits: the dropped component, then two at 21 bits and one at 20.
				p += key * 8;
				ulong value = BitConverter.ToUInt64( _data, p );
				int dropped = (int)(value >> 62);
				float sum = 0f;
				int shift = 0, taken = 0;
				for ( int i = 0; i < 4; i++ )
				{
					if ( i == dropped ) continue;
					if ( taken < 2 )
					{
						c[i] = ((value >> shift) & 0x1FFFFF) / 1482910f - 0.70710678f;
						shift += 21;
					}
					else
					{
						c[i] = ((value >> shift) & 0xFFFFF) / 741454f - 0.70710678f;
						shift += 20;
					}
					sum += c[i] * c[i];
					taken++;
				}
				c[dropped] = MathF.Sqrt( Math.Max( 0f, 1f - sum ) );
				break;
			}
			case 1:
				p += key * 16;
				return Quaternion.Normalize( new Quaternion( F32( p ), F32( p + 4 ), F32( p + 8 ), F32( p + 12 ) ) );
			default:
				return Quaternion.Identity;
		}

		return Quaternion.Normalize( new Quaternion( c[0], c[1], c[2], c[3] ) );
	}
}
