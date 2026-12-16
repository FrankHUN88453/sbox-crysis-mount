using System;
using System.Collections.Generic;

namespace CrysisMount.Formats;

/// <summary>
/// The compiled terrain of a level: a tree of squares, each split in four down to sectors,
/// and each sector holding a grid of heights. Only the heights are read here; the plants and
/// buildings stored further on in the same file are not.
/// </summary>
public sealed class TerrainFile
{
	public sealed class Sector
	{
		/// <summary>Corner of the sector in metres.</summary>
		public float X, Y;

		/// <summary>Samples along one side; the first and last lie on the sector's edges.</summary>
		public int Samples;

		/// <summary>Heights in metres, indexed [x * Samples + y].</summary>
		public float[] Heights;

		/// <summary>The kind of ground most of the sector is made of, as numbered in the level's own list.</summary>
		public int Surface;
	}

	/// <summary>Length of one side of the whole terrain, in metres.</summary>
	public float WorldSize { get; private set; }

	/// <summary>Length of one side of a sector, in metres.</summary>
	public float SectorSize { get; private set; }

	public float WaterLevel { get; private set; }

	readonly Dictionary<(int, int), Sector> _sectors = new();

	public IEnumerable<Sector> Sectors => _sectors.Values;

	public TerrainFile( byte[] data )
	{
		if ( data.Length < 64 ) throw new InvalidOperationException( "not a terrain file" );

		int samples = BitConverter.ToInt32( data, 8 );
		int unit = BitConverter.ToInt32( data, 12 );
		int sector = BitConverter.ToInt32( data, 16 );
		WaterLevel = BitConverter.ToSingle( data, 28 );
		WorldSize = samples * unit;
		SectorSize = sector;
		if ( WorldSize <= 0f || sector <= 0 ) throw new InvalidOperationException( "terrain header makes no sense" );

		// The tree follows tables of varying length; its root is the first square that spans the whole terrain.
		int offset = -1;
		for ( int o = 40; o + 48 <= data.Length; o += 4 )
		{
			if ( !LooksLikeNode( data, o ) ) continue;
			if ( BitConverter.ToSingle( data, o + 4 ) != 0f || BitConverter.ToSingle( data, o + 8 ) != 0f ) continue;
			if ( BitConverter.ToSingle( data, o + 16 ) != WorldSize || BitConverter.ToSingle( data, o + 20 ) != WorldSize ) continue;
			offset = o;
			break;
		}

		if ( offset < 0 ) throw new InvalidOperationException( "terrain tree not found" );

		// Every level of the tree is stored in full, parents before their children.
		int levels = (int)Math.Round( Math.Log2( WorldSize / sector ) );
		long expected = ( ( 1L << ( 2 * ( levels + 1 ) ) ) - 1 ) / 3;

		for ( long n = 0; n < expected && offset + 44 <= data.Length; n++ )
		{
			if ( !LooksLikeNode( data, offset ) ) break;

			float minX = BitConverter.ToSingle( data, offset + 4 );
			float minY = BitConverter.ToSingle( data, offset + 8 );
			float maxX = BitConverter.ToSingle( data, offset + 16 );
			float start = BitConverter.ToSingle( data, offset + 28 );
			float step = BitConverter.ToSingle( data, offset + 32 );
			int size = BitConverter.ToInt32( data, offset + 36 );
			int kinds = BitConverter.ToInt32( data, offset + 40 );
			if ( size < 0 || size > 1025 || kinds < 0 || kinds > 64 ) break;

			int heights = offset + 44;
			int after = heights + ( ( size * size * 2 + 3 ) & ~3 ) + 20;
			if ( after + kinds > data.Length ) break;

			if ( size >= 2 && maxX - minX == sector )
			{
				// The top twelve bits of a sample are its height, the rest says which kind of ground it is.
				var counts = new int[16];
				var sectorData = new Sector { X = minX, Y = minY, Samples = size, Heights = new float[size * size] };
				for ( int i = 0; i < size * size; i++ )
				{
					ushort value = BitConverter.ToUInt16( data, heights + i * 2 );
					sectorData.Heights[i] = start + ( value & 0xFFF0 ) * step;
					counts[value & 0xF]++;
				}

				int most = 0;
				for ( int i = 1; i < 16; i++ ) if ( counts[i] > counts[most] ) most = i;
				sectorData.Surface = most < kinds ? data[after + most] : -1;

				_sectors[((int)( minX / sector ), (int)( minY / sector ))] = sectorData;
			}

			offset = after + ( ( kinds + 3 ) & ~3 );
		}

		try
		{
			ReadNames( data );
			if ( offset + 32 <= data.Length ) ReadObjects( data, offset );
		}
		catch ( Exception )
		{
			// Whatever was read before the file stopped making sense is still good.
		}
	}

	/// <summary>A plant, rock or other thing scattered over the ground.</summary>
	public struct Plant
	{
		public int Kind;
		public System.Numerics.Vector3 Position;
		public float Scale;

		/// <summary>Turn about the vertical, in degrees.</summary>
		public float Angle;
	}

	/// <summary>A fixed piece of the level: a building part, a cliff, a wall.</summary>
	public struct Fixture
	{
		public int Kind;

		/// <summary>Which of the level's listed materials it wears instead of its own, or -1 for its own.</summary>
		public int Material;

		/// <summary>Where each of the model's three axes ends up, and where its origin does.</summary>
		public System.Numerics.Vector3 AxisX, AxisY, AxisZ, Position;

		/// <summary>The box the level says it fills once placed: a check on how its placement is read.</summary>
		public System.Numerics.Vector3 Min, Max;
	}

	/// <summary>Model file of each kind of plant; empty where a kind has none.</summary>
	public List<string> PlantModels { get; } = new();

	/// <summary>Model file of each kind of fixture. Names starting with %level% are in the level's own archive.</summary>
	public List<string> FixtureModels { get; } = new();

	/// <summary>Materials a fixture may wear instead of its own.</summary>
	public List<string> FixtureMaterials { get; } = new();

	public List<Plant> Plants { get; } = new();
	public List<Fixture> Fixtures { get; } = new();

	const int PlantEntry = 336, FixtureEntry = 256;

	/// <summary>
	/// Two tables of model names sit ahead of the terrain: the kinds of plants, each with its settings,
	/// then the kinds of fixtures. Each is preceded by its length.
	/// </summary>
	void ReadNames( byte[] data )
	{
		// The first model name in the file is the first plant's.
		int first = -1;
		for ( int i = 44; i + 4 < data.Length && i < 4_000_000; i++ )
		{
			if ( data[i] != '.' || ( data[i + 1] | 0x20 ) != 'c' || ( data[i + 2] | 0x20 ) != 'g' || ( data[i + 3] | 0x20 ) != 'f' ) continue;
			first = i;
			break;
		}

		if ( first < 0 ) return;
		while ( first > 44 && data[first - 1] >= 32 && data[first - 1] < 127 ) first--;

		// Kinds without a model leave empty entries, so the table may begin some entries before the first name.
		int table = -1, count = 0;
		for ( int back = 0; back < 64 && table < 0; back++ )
		{
			int start = first - back * PlantEntry;
			if ( start < 48 ) break;
			int n = BitConverter.ToInt32( data, start - 4 );
			if ( n > back && n <= 4096 && start + (long)n * PlantEntry + 4 <= data.Length )
			{
				int fixtures = BitConverter.ToInt32( data, start + n * PlantEntry );
				if ( fixtures >= 0 && fixtures <= 65536 ) { table = start; count = n; }
			}
		}

		if ( table < 0 ) return;

		for ( int i = 0; i < count; i++ ) PlantModels.Add( Text( data, table + i * PlantEntry, 256 ) );

		int next = table + count * PlantEntry;
		int fixtureCount = BitConverter.ToInt32( data, next );
		next += 4;
		for ( int i = 0; i < fixtureCount && next + ( i + 1 ) * FixtureEntry <= data.Length; i++ )
			FixtureModels.Add( Text( data, next + i * FixtureEntry, FixtureEntry ) );

		// Then the materials that fixtures may wear in place of their own.
		next += fixtureCount * FixtureEntry;
		if ( next + 4 > data.Length ) return;
		int materialCount = BitConverter.ToInt32( data, next );
		next += 4;
		for ( int i = 0; i < materialCount && materialCount <= 65536 && next + ( i + 1 ) * FixtureEntry <= data.Length; i++ )
			FixtureMaterials.Add( Text( data, next + i * FixtureEntry, FixtureEntry ) );
	}

	static bool LooksLikeObject( byte[] data, int p )
	{
		int type = BitConverter.ToInt32( data, p );
		if ( type != 1 && type != 2 && type != 7 && type != 10 && type != 11 && type != 12 ) return false;
		if ( BitConverter.ToInt32( data, p + 28 ) != 0 ) return false;

		for ( int axis = 0; axis < 3; axis++ )
		{
			float low = BitConverter.ToSingle( data, p + 4 + axis * 4 ), high = BitConverter.ToSingle( data, p + 16 + axis * 4 );
			if ( float.IsNaN( low ) || float.IsNaN( high ) || low > high || low < -3000f || high > 20000f || high - low > 6000f ) return false;
		}

		return true;
	}

	static string Text( byte[] data, int offset, int most )
	{
		int length = 0;
		while ( length < most && data[offset + length] != 0 ) length++;
		return System.Text.Encoding.ASCII.GetString( data, offset, length );
	}

	/// <summary>
	/// After the terrain comes a tree of boxes, each holding the things that stand inside it and then its smaller boxes.
	/// Every thing starts with what it is, its bounds and a few shared settings.
	/// </summary>
	int ReadObjects( byte[] data, int offset )
	{
		if ( offset + 32 > data.Length ) throw new InvalidOperationException( "object tree cut short" );

		short children = BitConverter.ToInt16( data, offset + 2 );
		int size = BitConverter.ToInt32( data, offset + 28 );
		int p = offset + 32, end = p + size;
		if ( size < 0 || end > data.Length ) throw new InvalidOperationException( "object tree cut short" );

		while ( p + 40 <= end )
		{
			int type = BitConverter.ToInt32( data, p );
			if ( type == 2 && p + 64 <= end )
			{
				Plants.Add( new Plant
				{
					Kind = BitConverter.ToUInt16( data, p + 36 ),
					Position = new System.Numerics.Vector3( BitConverter.ToSingle( data, p + 40 ), BitConverter.ToSingle( data, p + 44 ), BitConverter.ToSingle( data, p + 48 ) ),
					Scale = BitConverter.ToSingle( data, p + 52 ),
					// The three bytes before it hold the colour of the ground it stands on; the turn comes after them.
					Angle = data[p + 60] * 360f / 255f,
				} );
				p += 64;
			}
			else if ( type == 1 && p + 100 <= end )
			{
				float M( int i ) => BitConverter.ToSingle( data, p + 40 + i * 4 );
				Fixtures.Add( new Fixture
				{
					Kind = BitConverter.ToUInt16( data, p + 36 ),
					Material = BitConverter.ToInt32( data, p + 92 ),
					Min = new System.Numerics.Vector3( BitConverter.ToSingle( data, p + 4 ), BitConverter.ToSingle( data, p + 8 ), BitConverter.ToSingle( data, p + 12 ) ),
					Max = new System.Numerics.Vector3( BitConverter.ToSingle( data, p + 16 ), BitConverter.ToSingle( data, p + 20 ), BitConverter.ToSingle( data, p + 24 ) ),
					AxisX = new System.Numerics.Vector3( M( 0 ), M( 4 ), M( 8 ) ),
					AxisY = new System.Numerics.Vector3( M( 1 ), M( 5 ), M( 9 ) ),
					AxisZ = new System.Numerics.Vector3( M( 2 ), M( 6 ), M( 10 ) ),
					Position = new System.Numerics.Vector3( M( 3 ), M( 7 ), M( 11 ) ),
				} );
				p += 100;
			}
			else if ( type == 7 ) p += 116;   // a decal
			else if ( type == 12 ) p += 68;   // a far-off cloud
			else
			{
				// Roads and waves vary in length: step on to whatever next looks like the start of a thing.
				int q = p + 40;
				while ( q + 40 <= end && !LooksLikeObject( data, q ) ) q += 4;
				p = q + 40 <= end ? q : end;
			}
		}

		offset = end;
		for ( int i = 0; i < 8; i++ )
			if ( ( children & ( 1 << i ) ) != 0 ) offset = ReadObjects( data, offset );
		return offset;
	}

	static bool LooksLikeNode( byte[] data, int o )
	{
		short version = BitConverter.ToInt16( data, o );
		short holes = BitConverter.ToInt16( data, o + 2 );
		if ( version < 1 || version > 20 || holes < 0 || holes > 1 ) return false;

		float width = BitConverter.ToSingle( data, o + 16 ) - BitConverter.ToSingle( data, o + 4 );
		float depth = BitConverter.ToSingle( data, o + 20 ) - BitConverter.ToSingle( data, o + 8 );
		return width > 0f && width == depth;
	}

	public Sector SectorAt( float x, float y ) =>
		_sectors.TryGetValue( ((int)MathF.Floor( x / SectorSize ), (int)MathF.Floor( y / SectorSize )), out var sector ) ? sector : null;

	/// <summary>Height of the ground at a point, in metres, or null outside the terrain.</summary>
	public float? HeightAt( float x, float y )
	{
		var sector = SectorAt( x, y );
		if ( sector is null ) return null;

		int n = sector.Samples;
		float fx = Math.Clamp( ( x - sector.X ) / SectorSize * ( n - 1 ), 0f, n - 1 );
		float fy = Math.Clamp( ( y - sector.Y ) / SectorSize * ( n - 1 ), 0f, n - 1 );
		int ix = Math.Min( (int)fx, n - 2 ), iy = Math.Min( (int)fy, n - 2 );
		float tx = fx - ix, ty = fy - iy;

		float a = sector.Heights[ix * n + iy], b = sector.Heights[( ix + 1 ) * n + iy];
		float c = sector.Heights[ix * n + iy + 1], d = sector.Heights[( ix + 1 ) * n + iy + 1];
		return ( a * ( 1f - tx ) + b * tx ) * ( 1f - ty ) + ( c * ( 1f - tx ) + d * tx ) * ty;
	}
}
