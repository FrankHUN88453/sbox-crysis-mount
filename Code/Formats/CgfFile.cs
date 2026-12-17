using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CrysisMount.Formats;

// Inside the namespace so these win over the engine's own global vector types.
using System.Numerics;

/// <summary>
/// Reads the render geometry out of a compiled CryEngine chunk file (.cgf, .cga, .chr).
/// Positions are returned in CryEngine space (metres, X right, Y forward, Z up), already moved
/// by their node transform, so a multi-part object comes out assembled.
/// </summary>
public sealed class CgfFile
{
	public sealed class Subset
	{
		public int FirstIndex;
		public int IndexCount;
		public int MaterialId;
	}

	public sealed class Part
	{
		public string NodeName;

		/// <summary>The name of the node this part hangs from in the model, or null at the top.</summary>
		public string ParentName;

		/// <summary>Where the part's node sits in the model and how it is turned: what the part turns about when it moves.</summary>
		public Matrix4x4 World = Matrix4x4.Identity;
		public Vector3[] Positions;
		public Vector3[] Normals;
		public Vector2[] TexCoords;

		/// <summary>The way each vertex's relief picture runs across the surface; the fourth value is the sign its other way is turned by.</summary>
		public Vector4[] Tangents;

		/// <summary>A colour for each vertex, where the file has them: red, green, blue and a fourth value.</summary>
		public Color32[] Colors;
		public int[] Indices;
		public List<Subset> Subsets = new();
	}

	public sealed class Helper
	{
		public string Name;
		public Vector3 Position;
		public Matrix4x4 Transform;

		/// <summary>The name of the node this helper hangs from in the model, or null at the top.</summary>
		public string ParentName;
	}

	const uint ChunkMesh = 0xCCCC0000;
	const uint ChunkHelper = 0xCCCC0001;
	const uint ChunkNode = 0xCCCC000B;
	const uint ChunkMtlName = 0xCCCC0014;
	const uint ChunkDataStream = 0xCCCC0016;
	const uint ChunkMeshSubsets = 0xCCCC0017;

	const int StreamPositions = 0;
	const int StreamNormals = 1;
	const int StreamTexCoords = 2;
	const int StreamColors = 3;
	const int StreamIndices = 5;
	const int StreamTangents = 6;

	const int MeshIsEmpty = 1;

	struct Chunk
	{
		public uint Type;
		public uint Version;
		public int Offset;
		public int Id;
		public int Size;
	}

	sealed class Node
	{
		public string Name;
		public int ObjectId;
		public int ParentId;
		public int Id;
		public Matrix4x4 Local;
	}

	public List<Part> Parts { get; } = new();
	public List<Helper> Helpers { get; } = new();

	/// <summary>
	/// The material file this geometry names, without extension. Relative to the model's folder unless it has a path.
	/// </summary>
	public string MaterialName { get; private set; }

	readonly byte[] _data;
	readonly Dictionary<int, Chunk> _chunks = new();
	readonly List<Chunk> _ordered = new();

	public CgfFile( byte[] data )
	{
		_data = data;
		ReadChunkTable();
		ReadMaterialName();
		ReadGeometry();
		ReadSkeleton();
	}

	int I32( int offset ) => BitConverter.ToInt32( _data, offset );
	float F32( int offset ) => BitConverter.ToSingle( _data, offset );

	string Text( int offset, int max )
	{
		int end = offset;
		int limit = Math.Min( _data.Length, offset + max );
		while ( end < limit && _data[end] != 0 ) end++;
		return Encoding.ASCII.GetString( _data, offset, end - offset );
	}

	void ReadChunkTable()
	{
		if ( _data.Length < 24 || Encoding.ASCII.GetString( _data, 0, 6 ) != "CryTek" )
			throw new InvalidDataException( "Not a CryTek chunk file" );

		uint version = BitConverter.ToUInt32( _data, 12 );
		int table = I32( 16 );
		int entrySize = version switch
		{
			0x744 => 16,
			0x745 => 20,
			_ => throw new InvalidDataException( $"Unsupported chunk file version 0x{version:x}" )
		};

		int count = I32( table );
		if ( count < 0 || table + 4 + (long)count * entrySize > _data.Length ) throw new InvalidDataException( "Bad chunk table" );

		for ( int i = 0; i < count; i++ )
		{
			int p = table + 4 + i * entrySize;
			var chunk = new Chunk
			{
				Type = BitConverter.ToUInt32( _data, p ),
				Version = BitConverter.ToUInt32( _data, p + 4 ),
				Offset = I32( p + 8 ),
				Id = I32( p + 12 ),
				Size = entrySize == 20 ? I32( p + 16 ) : -1
			};

			if ( chunk.Offset <= 0 || chunk.Offset >= _data.Length ) continue;
			_ordered.Add( chunk );
			_chunks[chunk.Id] = chunk;
		}

		// The older table has no sizes: a chunk runs to the next one, the last to the table.
		var byOffset = new List<Chunk>( _ordered );
		byOffset.Sort( ( a, b ) => a.Offset.CompareTo( b.Offset ) );
		for ( int i = 0; i < byOffset.Count; i++ )
		{
			var chunk = byOffset[i];
			if ( chunk.Size > 0 ) continue;
			int end = i + 1 < byOffset.Count ? byOffset[i + 1].Offset : (table > chunk.Offset ? table : _data.Length);
			chunk.Size = end - chunk.Offset;
			_chunks[chunk.Id] = chunk;
			int index = _ordered.FindIndex( x => x.Id == chunk.Id && x.Offset == chunk.Offset );
			if ( index >= 0 ) _ordered[index] = chunk;
		}
	}

	const uint ChunkBones = 0xACDC0000;
	const uint ChunkSkinVertices = 0xACDC0005;
	const uint ChunkVertexMap = 0xACDC0006;
	const int BoneSize = 584;

	public sealed class Bone
	{
		public string Name;
		/// <summary>The id animations address this bone by.</summary>
		public uint ControllerId;
		public int Parent = -1;
		public Matrix4x4 WorldToBone, BoneToWorld;
	}

	public List<Bone> Bones { get; } = new();

	/// <summary>Four bone numbers per vertex of the skin mesh, and their weights. Null for rigid geometry.</summary>
	public int[] SkinBones { get; private set; }
	public float[] SkinWeights { get; private set; }

	Matrix4x4 Matrix34( int p ) => new(
		F32( p ), F32( p + 16 ), F32( p + 32 ), 0f,
		F32( p + 4 ), F32( p + 20 ), F32( p + 36 ), 0f,
		F32( p + 8 ), F32( p + 24 ), F32( p + 40 ), 0f,
		F32( p + 12 ), F32( p + 28 ), F32( p + 44 ), 1f );

	void ReadSkeleton()
	{
		Chunk bones = default, skin = default, map = default;
		foreach ( var chunk in _ordered )
		{
			if ( chunk.Type == ChunkBones ) bones = chunk;
			else if ( chunk.Type == ChunkSkinVertices ) skin = chunk;
			else if ( chunk.Type == ChunkVertexMap ) map = chunk;
		}

		if ( bones.Offset == 0 || bones.Size < 48 + BoneSize ) return;

		int count = (bones.Size - 48) / BoneSize;
		for ( int i = 0; i < count; i++ )
		{
			int p = bones.Offset + 48 + i * BoneSize;
			if ( p + BoneSize > _data.Length ) break;

			int parentOffset = I32( p + 572 );
			Bones.Add( new Bone
			{
				ControllerId = BitConverter.ToUInt32( _data, p ),
				WorldToBone = Matrix34( p + 216 ),
				BoneToWorld = Matrix34( p + 264 ),
				Name = Text( p + 312, 256 ),
				Parent = parentOffset != 0 && i + parentOffset >= 0 ? i + parentOffset : -1,
			} );
		}

		if ( skin.Offset == 0 || map.Offset == 0 || Parts.Count != 1 ) return;

		int vertices = Parts[0].Positions.Length;
		int skinCount = (skin.Size - 48) / 64;
		if ( map.Size - 16 < vertices * 2 || skinCount <= 0 ) return;

		SkinBones = new int[vertices * 4];
		SkinWeights = new float[vertices * 4];
		for ( int v = 0; v < vertices; v++ )
		{
			int source = BitConverter.ToUInt16( _data, map.Offset + 16 + v * 2 );
			if ( source >= skinCount ) { SkinWeights[v * 4] = 1f; continue; }

			int p = skin.Offset + 48 + source * 64 + 36;
			for ( int k = 0; k < 4; k++ )
			{
				int bone = BitConverter.ToUInt16( _data, p + k * 2 );
				SkinBones[v * 4 + k] = bone < Bones.Count ? bone : 0;
				SkinWeights[v * 4 + k] = F32( p + 8 + k * 4 );
			}
		}
	}

	void ReadMaterialName()
	{
		foreach ( var chunk in _ordered )
		{
			if ( chunk.Type != ChunkMtlName ) continue;

			// Version 0x800 has two flag words before the name, 0x744 has none. The first one in
			// the file is the root material; its sub materials follow.
			int p = chunk.Offset + 16;
			string name = chunk.Version == 0x800 ? Text( p + 8, 128 ) : Text( p, 128 );
			if ( name.Length == 0 ) continue;

			MaterialName = name;
			return;
		}
	}

	void ReadGeometry()
	{
		var nodes = new List<Node>();
		foreach ( var chunk in _ordered )
		{
			if ( chunk.Type != ChunkNode ) continue;
			int p = chunk.Offset + 16;
			if ( p + 64 + 20 + 64 > _data.Length ) continue;

			var node = new Node
			{
				Name = Text( p, 64 ),
				ObjectId = I32( p + 64 ),
				ParentId = I32( p + 68 ),
				Id = chunk.Id
			};

			int m = p + 64 + 20;
			node.Local = new Matrix4x4(
				F32( m ), F32( m + 4 ), F32( m + 8 ), F32( m + 12 ),
				F32( m + 16 ), F32( m + 20 ), F32( m + 24 ), F32( m + 28 ),
				F32( m + 32 ), F32( m + 36 ), F32( m + 40 ), F32( m + 44 ),
				// Node translations are stored in centimetres, geometry in metres.
				F32( m + 48 ) * 0.01f, F32( m + 52 ) * 0.01f, F32( m + 56 ) * 0.01f, 1f );

			nodes.Add( node );
		}

		var byId = new Dictionary<int, Node>();
		foreach ( var node in nodes ) byId[node.Id] = node;

		Matrix4x4 World( Node node )
		{
			var world = node.Local;
			int guard = 0;
			while ( node.ParentId != -1 && byId.TryGetValue( node.ParentId, out var parent ) && guard++ < 64 )
			{
				world *= parent.Local;
				node = parent;
			}

			return world;
		}

		var used = new HashSet<int>();
		var placed = new List<(Part Part, Matrix4x4 World)>();
		foreach ( var node in nodes )
		{
			if ( !_chunks.TryGetValue( node.ObjectId, out var obj ) ) continue;

			if ( obj.Type == ChunkHelper )
			{
				var world = World( node );
				Helpers.Add( new Helper { Name = node.Name, Position = world.Translation, Transform = world, ParentName = byId.TryGetValue( node.ParentId, out var above ) ? above.Name : null } );
				continue;
			}

			if ( obj.Type != ChunkMesh ) continue;
			used.Add( obj.Id );

			var part = ReadMesh( obj );
			if ( part is null ) continue;

			part.NodeName = node.Name;
			part.ParentName = byId.TryGetValue( node.ParentId, out var hangsFrom ) ? hangsFrom.Name : null;
			part.World = World( node );
			placed.Add( (part, part.World) );
			Parts.Add( part );
		}

		// A model made of several parts needs each put where its node says, or a house falls into a heap.
		// A model that is one mesh is used as that mesh stands: its node only records where the thing stood
		// in its maker's scene, which can be a hundred metres from where the game means it to be.
		int whole = 0;
		foreach ( var (part, _) in placed )
		{
			string name = part.NodeName ?? "";
			bool extra = name.StartsWith( '$' ) || name.StartsWith( "piece", StringComparison.OrdinalIgnoreCase ) || name.StartsWith( "remain", StringComparison.OrdinalIgnoreCase );
			if ( !extra ) whole++;
		}

		if ( ApplyNodeTransforms && whole != 1 )
		{
			foreach ( var (part, world) in placed ) Apply( part, world );
		}

		// Character files have no nodes pointing at their skin mesh.
		foreach ( var chunk in _ordered )
		{
			if ( chunk.Type != ChunkMesh || used.Contains( chunk.Id ) ) continue;
			var part = ReadMesh( chunk );
			if ( part is null ) continue;
			part.NodeName = "mesh";
			Parts.Add( part );
		}
	}

	/// <summary>Only for checking how files are read: leaves every part where its own mesh puts it.</summary>
	public static bool ApplyNodeTransforms = true;

	static void Apply( Part part, Matrix4x4 world )
	{
		if ( world.IsIdentity ) return;

		for ( int i = 0; i < part.Positions.Length; i++ )
			part.Positions[i] = Vector3.Transform( part.Positions[i], world );

		if ( part.Normals is null ) return;
		for ( int i = 0; i < part.Normals.Length; i++ )
		{
			var n = Vector3.TransformNormal( part.Normals[i], world );
			float length = n.Length();
			part.Normals[i] = length > 1e-6f ? n / length : Vector3.UnitZ;
		}

		if ( part.Tangents is null ) return;
		// A part put in place mirrored has its two ways across the surface swap hands.
		float hand = world.GetDeterminant() < 0f ? -1f : 1f;
		for ( int i = 0; i < part.Tangents.Length; i++ )
		{
			var old = part.Tangents[i];
			var t = Vector3.TransformNormal( new Vector3( old.X, old.Y, old.Z ), world );
			if ( t.Length() > 1e-6f ) part.Tangents[i] = new Vector4( Vector3.Normalize( t ), old.W * hand );
		}
	}

	Part ReadMesh( Chunk chunk )
	{
		if ( chunk.Version != 0x800 ) return null;

		int p = chunk.Offset + 16;
		if ( p + 28 + 16 * 4 > _data.Length ) return null;

		int flags = I32( p );
		int vertexCount = I32( p + 8 );
		int indexCount = I32( p + 12 );
		int subsetsChunk = I32( p + 20 );
		if ( (flags & MeshIsEmpty) != 0 || vertexCount <= 0 || indexCount <= 0 ) return null;

		int streams = p + 28;
		var positions = ReadStream( I32( streams + StreamPositions * 4 ), StreamPositions, out int posSize, out int posCount );
		var indices = ReadStream( I32( streams + StreamIndices * 4 ), StreamIndices, out int indexSize, out int indexElements );
		if ( positions < 0 || indices < 0 || posCount <= 0 || indexElements <= 0 ) return null;
		if ( posSize != 12 && posSize != 16 ) return null;

		var part = new Part { Positions = new Vector3[posCount] };
		for ( int i = 0; i < posCount; i++ )
		{
			int o = positions + i * posSize;
			part.Positions[i] = new Vector3( F32( o ), F32( o + 4 ), F32( o + 8 ) );
		}

		var normals = ReadStream( I32( streams + StreamNormals * 4 ), StreamNormals, out int normalSize, out int normalCount );
		if ( normals >= 0 && normalSize == 12 && normalCount == posCount )
		{
			part.Normals = new Vector3[posCount];
			for ( int i = 0; i < posCount; i++ )
			{
				int o = normals + i * 12;
				part.Normals[i] = new Vector3( F32( o ), F32( o + 4 ), F32( o + 8 ) );
			}
		}

		var uvs = ReadStream( I32( streams + StreamTexCoords * 4 ), StreamTexCoords, out int uvSize, out int uvCount );
		if ( uvs >= 0 && uvSize == 8 && uvCount == posCount )
		{
			part.TexCoords = new Vector2[posCount];
			for ( int i = 0; i < posCount; i++ )
			{
				int o = uvs + i * 8;
				part.TexCoords[i] = new Vector2( F32( o ), F32( o + 4 ) );
			}
		}

		var colors = ReadStream( I32( streams + StreamColors * 4 ), StreamColors, out int colorSize, out int colorCount );
		if ( colors >= 0 && ( colorSize == 4 || colorSize == 3 ) && colorCount == posCount )
		{
			part.Colors = new Color32[posCount];
			for ( int i = 0; i < posCount; i++ )
			{
				int o = colors + i * colorSize;
				part.Colors[i] = new Color32( _data[o], _data[o + 1], _data[o + 2], colorSize == 4 ? _data[o + 3] : (byte)255 );
			}
		}

		// Compiled geometry keeps its shading normal in the tangent frame; the plain normal stream is
		// often stale, so the tangent frame wins when there is one.
		var tangents = ReadStream( I32( streams + StreamTangents * 4 ), StreamTangents, out int tangentSize, out int tangentCount );
		if ( tangents >= 0 && tangentSize == 16 && tangentCount == posCount )
		{
			part.Normals ??= new Vector3[posCount];
			part.Tangents = new Vector4[posCount];
			for ( int i = 0; i < posCount; i++ )
			{
				int o = tangents + i * 16;
				var t = new Vector3( BitConverter.ToInt16( _data, o ), BitConverter.ToInt16( _data, o + 2 ), BitConverter.ToInt16( _data, o + 4 ) );
				var b = new Vector3( BitConverter.ToInt16( _data, o + 8 ), BitConverter.ToInt16( _data, o + 10 ), BitConverter.ToInt16( _data, o + 12 ) );
				var n = Vector3.Cross( t, b );
				if ( BitConverter.ToInt16( _data, o + 6 ) < 0 ) n = -n;
				float length = n.Length();
				if ( length > 1e-3f ) part.Normals[i] = n / length;
				else if ( part.Normals[i] == default ) part.Normals[i] = Vector3.UnitZ;

				// The file's second way is the one green leans along; this engine's shaders turn green over, so it goes in reversed.
				if ( t.Length() > 1e-3f ) part.Tangents[i] = new Vector4( Vector3.Normalize( t ), Vector3.Dot( Vector3.Cross( part.Normals[i], t ), b ) > 0f ? -1f : 1f );
			}
		}

		part.Indices = new int[indexElements];
		for ( int i = 0; i < indexElements; i++ )
		{
			int index = indexSize == 2 ? BitConverter.ToUInt16( _data, indices + i * 2 ) : I32( indices + i * 4 );
			part.Indices[i] = (uint)index < (uint)posCount ? index : 0;
		}

		if ( _chunks.TryGetValue( subsetsChunk, out var subsets ) && subsets.Type == ChunkMeshSubsets )
		{
			int s = subsets.Offset + 16;
			int count = I32( s + 4 );
			for ( int i = 0; i < count; i++ )
			{
				int o = s + 16 + i * 36;
				if ( o + 36 > _data.Length ) break;

				int first = I32( o );
				int number = I32( o + 4 );
				if ( first < 0 || number <= 0 || first + number > indexElements ) continue;
				part.Subsets.Add( new Subset { FirstIndex = first, IndexCount = number - number % 3, MaterialId = I32( o + 16 ) } );
			}
		}

		if ( part.Subsets.Count == 0 )
			part.Subsets.Add( new Subset { FirstIndex = 0, IndexCount = indexElements - indexElements % 3, MaterialId = 0 } );

		return part;
	}

	/// <summary>
	/// Returns the offset of a data stream's elements, or -1 if the chunk isn't that kind of stream.
	/// </summary>
	int ReadStream( int chunkId, int expectedType, out int elementSize, out int count )
	{
		elementSize = 0;
		count = 0;
		if ( chunkId == 0 || !_chunks.TryGetValue( chunkId, out var chunk ) || chunk.Type != ChunkDataStream ) return -1;

		int p = chunk.Offset + 16;
		if ( p + 24 > _data.Length || I32( p + 4 ) != expectedType ) return -1;

		count = I32( p + 8 );
		elementSize = I32( p + 12 );
		int data = p + 24;
		if ( count < 0 || elementSize <= 0 || data + (long)count * elementSize > _data.Length ) return -1;
		return data;
	}
}


