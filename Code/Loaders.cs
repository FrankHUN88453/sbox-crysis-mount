using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount;

/// <summary>
/// Builds a model out of one of the game's geometry files.
/// </summary>
public sealed class ModelLoader : ResourceLoader<GameMount>
{
	/// <summary>
	/// Set if triangles come out inside out: CryEngine winds its triangles counter clockwise.
	/// </summary>
	static readonly bool FlipWinding = false;

	/// <summary>
	/// Objects larger than this (in metres) are scenery rather than something to push around, so they
	/// collide with their real shape instead of a convex wrap.
	/// </summary>
	const float SceneryLength = 6f;

	readonly string _file;

	public ModelLoader( string file ) => _file = file;

	// Set when a model is built outside the mount's own list: a single part of a file, under a name of its own.
	GameMount _host;
	string _name;
	Func<string, bool> _keep;

	// Set when only some of the parts' materials are wanted, by their names: a rotor's blades apart from its blur.
	Func<string, bool> _keepMaterial;

	// Set when the model is to wear another of the game's materials than the one its file names: a vehicle's other paint.
	string _material;

	// Set for something that stands fixed: it collides with its real shape whatever its size.
	bool _hollow;

	GameMount H => _host ?? Host;
	string N => _name ?? Path;

	/// <summary>
	/// Build a model from only the parts of a file that <paramref name="keep"/> picks, such as one piece of something broken.
	/// </summary>
	public static Model Build( GameMount host, string file, string name, Func<string, bool> keep, bool hollow = false, string material = null, Func<string, bool> keepMaterial = null )
	{
		var loader = new ModelLoader( file ) { _host = host, _name = name, _keep = keep, _hollow = hollow, _material = material, _keepMaterial = keepMaterial };
		return loader.Load() as Model;
	}

	sealed class Batch
	{
		public readonly List<Vertex> Vertices = new();
		public readonly List<int> Indices = new();
		public readonly Dictionary<long, int> Remap = new();
		/// <summary>Which vertex of the file each vertex here came from.</summary>
		public readonly List<int> Sources = new();

		/// <summary>Whether the material says its colour is shaded by the colours the file keeps at each vertex.</summary>
		public bool Tinted;

		/// <summary>Whether the colours at each vertex say how a plant bends there rather than how it is shaded: kept as they are.</summary>
		public bool Bends;
	}

	/// <summary>A vertex that follows up to four bones.</summary>
	[System.Runtime.InteropServices.StructLayout( System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1 )]
	struct SkinVertex
	{
		public Vector3 Position;
		public Vector3 Normal;
		public Vector4 Tangent;
		public Vector2 TexCoord;
		public byte Bone0, Bone1, Bone2, Bone3;
		public byte Weight0, Weight1, Weight2, Weight3;

		public static readonly VertexAttribute[] Layout =
		{
			new( VertexAttributeType.Position, VertexAttributeFormat.Float32, 3, 0 ),
			new( VertexAttributeType.Normal, VertexAttributeFormat.Float32, 3, 0 ),
			new( VertexAttributeType.Tangent, VertexAttributeFormat.Float32, 4, 0 ),
			new( VertexAttributeType.TexCoord, VertexAttributeFormat.Float32, 2, 0 ),
			new( VertexAttributeType.BlendIndices, VertexAttributeFormat.UInt8, 4, 0 ),
			new( VertexAttributeType.BlendWeights, VertexAttributeFormat.UInt8, 4, 0 ),
		};
	}

	static readonly string[] RestVariants = { "akimbo", "zerog", "raised", "ironsight", "_fc_", "left", "layer", "crawl", "swim", "vehicle" };

	List<SkinVertex> Skin( Batch batch, CgfFile cgf )
	{
		var list = new List<SkinVertex>( batch.Vertices.Count );
		Span<int> weights = stackalloc int[4];

		for ( int i = 0; i < batch.Vertices.Count; i++ )
		{
			var v = batch.Vertices[i];
			int source = batch.Sources[i] * 4;

			// Weights as bytes that add up to exactly 255, so nothing shrinks towards the origin.
			float total = 0f;
			for ( int k = 0; k < 4; k++ ) total += Math.Max( 0f, cgf.SkinWeights[source + k] );
			int sum = 0, largest = 0;
			for ( int k = 0; k < 4; k++ )
			{
				weights[k] = total > 0f ? (int)MathF.Round( Math.Max( 0f, cgf.SkinWeights[source + k] ) / total * 255f ) : (k == 0 ? 255 : 0);
				sum += weights[k];
				if ( weights[k] > weights[largest] ) largest = k;
			}
			weights[largest] += 255 - sum;

			list.Add( new SkinVertex
			{
				Position = v.Position,
				Normal = v.Normal,
				Tangent = v.Tangent,
				TexCoord = new Vector2( v.TexCoord0.x, v.TexCoord0.y ),
				Bone0 = (byte)cgf.SkinBones[source], Bone1 = (byte)cgf.SkinBones[source + 1],
				Bone2 = (byte)cgf.SkinBones[source + 2], Bone3 = (byte)cgf.SkinBones[source + 3],
				Weight0 = (byte)weights[0], Weight1 = (byte)weights[1], Weight2 = (byte)weights[2], Weight3 = (byte)weights[3],
			} );
		}

		return list;
	}

	/// <summary>
	/// Gives the model its bones, and the animations its animation list names: each one is sampled out of
	/// the game's animation database frame by frame.
	/// </summary>
	void AddSkeleton( ModelBuilder builder, CgfFile cgf )
	{
		int count = cgf.Bones.Count;
		var inverse = new System.Numerics.Matrix4x4[count];
		var bindPosition = new System.Numerics.Vector3[count];
		var bindRotation = new System.Numerics.Quaternion[count];
		var names = new string[count];
		var taken = new HashSet<string>();

		for ( int i = 0; i < count; i++ )
		{
			var bone = cgf.Bones[i];
			// The inverse the file stores is mirrored for some bones; the one worked out here always fits.
			if ( !System.Numerics.Matrix4x4.Invert( bone.BoneToWorld, out inverse[i] ) ) inverse[i] = System.Numerics.Matrix4x4.Identity;

			string name = string.IsNullOrEmpty( bone.Name ) ? $"bone{i}" : bone.Name.ToLowerInvariant();
			while ( !taken.Add( name ) ) name += "_";
			names[i] = name;
		}

		for ( int i = 0; i < count; i++ )
		{
			var bone = cgf.Bones[i];
			var local = bone.Parent >= 0 && bone.Parent < count ? bone.BoneToWorld * inverse[bone.Parent] : bone.BoneToWorld;
			if ( !System.Numerics.Matrix4x4.Decompose( local, out _, out bindRotation[i], out bindPosition[i] ) )
			{
				bindRotation[i] = System.Numerics.Quaternion.Identity;
				bindPosition[i] = local.Translation;
			}

			System.Numerics.Matrix4x4.Decompose( bone.BoneToWorld, out _, out var worldRotation, out var worldPosition );
			builder.AddBone( names[i], GameMount.ToScene( worldPosition ), GameMount.ToSceneRotation( worldRotation ),
				bone.Parent >= 0 && bone.Parent < count ? names[bone.Parent] : null );
		}

		var list = H.ReadFile( _file[..^4] + ".cal" );
		if ( list is null ) return;

		string folder = "", tracks = null;
		var entries = new List<(string Name, string File)>();
		foreach ( var raw in System.Text.Encoding.ASCII.GetString( list ).Split( '\n' ) )
		{
			string line = raw.Trim();
			if ( line.Length == 0 || line.StartsWith( "//" ) || line.StartsWith( "--" ) ) continue;
			int equals = line.IndexOf( '=' );
			if ( equals <= 0 ) continue;

			string key = line[..equals].Trim(), value = line[(equals + 1)..].Trim();
			if ( key.Equals( "#filepath", StringComparison.OrdinalIgnoreCase ) ) folder = PakFile.Normalize( value ).TrimEnd( '/' ) + "/";
			else if ( key.Equals( "$TracksDatabase", StringComparison.OrdinalIgnoreCase ) ) tracks = value;
			else if ( key[0] != '#' && key[0] != '$' && key[0] != '_' ) entries.Add( (key.ToLowerInvariant(), PakFile.Normalize( value )) );
		}

		var database = tracks is null ? null : H.LoadAnimations( tracks );
		if ( database is null ) return;

		// The skeleton's own pose has the weapon's parts pulled apart. Animations that move only a few
		// bones are meant to play over the idle, so that is the pose everything else starts from.
		var rest = entries.Where( x => x.Name.StartsWith( "idle" ) )
			.OrderBy( x => RestVariants.Count( v => x.Name.Contains( v ) ) ).ThenBy( x => x.Name.Length )
			.Select( x => database.Animations.GetValueOrDefault( folder + x.File ) ).FirstOrDefault( x => x is not null );
		if ( rest is not null )
		{
			for ( int i = 0; i < count; i++ )
				database.Sample( rest, cgf.Bones[i].ControllerId, rest.Start, ref bindPosition[i], ref bindRotation[i] );
		}

		// Mounting points for scopes and the like are parked out of sight until a layer animation brings
		// them onto the weapon. Layers aren't played here, so those bones are kept where the layers put them.
		var mounted = new Dictionary<int, (System.Numerics.Vector3 Position, System.Numerics.Quaternion Rotation)>();
		foreach ( var (name, file) in entries )
		{
			if ( !name.Contains( "on_layer" ) || !database.Animations.TryGetValue( folder + file, out var layer ) ) continue;

			for ( int i = 0; i < count; i++ )
			{
				if ( !names[i].Contains( "attach" ) || !layer.Tracks.ContainsKey( cgf.Bones[i].ControllerId ) ) continue;
				var position = bindPosition[i];
				var rotation = bindRotation[i];
				database.Sample( layer, cgf.Bones[i].ControllerId, layer.End, ref position, ref rotation );
				mounted[i] = (position, rotation);
			}
		}

		foreach ( var (bone, pose) in mounted )
		{
			bindPosition[bone] = pose.Position;
			bindRotation[bone] = pose.Rotation;
		}

		var frame = new Transform[count];
		foreach ( var (name, file) in entries )
		{
			if ( !database.Animations.TryGetValue( folder + file, out var animation ) ) continue;

			int frames = Math.Clamp( animation.End - animation.Start + 1, 1, 900 );
			var sequence = builder.AddAnimation( name, 1f / animation.SecondsPerFrame ).WithLooping( name.StartsWith( "idle" ) );

			for ( int f = 0; f < frames; f++ )
			{
				for ( int i = 0; i < count; i++ )
				{
					var position = bindPosition[i];
					var rotation = bindRotation[i];
					if ( !mounted.ContainsKey( i ) )
						database.Sample( animation, cgf.Bones[i].ControllerId, animation.Start + f, ref position, ref rotation );
					frame[i] = new Transform( GameMount.ToScene( position ), GameMount.ToSceneRotation( rotation ) );
				}

				sequence.AddFrame( frame.AsSpan() );
			}
		}
	}

	protected override object Load()
	{
		var data = H.ReadFile( _file );
		if ( data is null ) return null;

		var cgf = new CgfFile( data );

		var batches = new Dictionary<Material, Batch>();
		var collisionVertices = new List<Vector3>();
		var collisionIndices = new List<int>();
		var collisionKinds = new List<byte>();
		var kinds = new List<string>();
		var kindCounts = new List<int>();
		var bounds = new BBox();
		bool any = false;

		// A thing that can be broken carries its broken state in the same file: what remains of it and the
		// pieces that fly off. Only the whole thing is shown.
		bool hasWhole = cgf.Parts.Any( x => !IsBrokenPart( x.NodeName ) );

		for ( int partIndex = 0; partIndex < cgf.Parts.Count; partIndex++ )
		{
			var part = cgf.Parts[partIndex];
			if ( _keep is not null ? !_keep( part.NodeName ) : hasWhole && IsBrokenPart( part.NodeName ) ) continue;
			int collisionBase = collisionVertices.Count;
			bool partDrawn = false;

			foreach ( var subset in part.Subsets )
			{
				if ( _keepMaterial is not null && !_keepMaterial( H.SubMaterialName( _file, _material ?? cgf.MaterialName, subset.MaterialId ) ?? "" ) ) continue;
				var material = H.LoadMaterial( _file, _material ?? cgf.MaterialName, subset.MaterialId );
				if ( material is null ) continue;

				if ( !batches.TryGetValue( material, out var batch ) ) batches[material] = batch = new Batch { Tinted = H.TintedByVertex( _file, _material ?? cgf.MaterialName, subset.MaterialId ), Bends = H.BentByVertex( _file, _material ?? cgf.MaterialName, subset.MaterialId ) };

				// What each face is made of goes with it, so a hit leaves the right mark and makes the right sound.
				string made = H.SurfaceKind( _file, _material ?? cgf.MaterialName, subset.MaterialId );
				int kind = kinds.IndexOf( made );
				if ( kind < 0 && kinds.Count < 250 ) { kind = kinds.Count; kinds.Add( made ); kindCounts.Add( 0 ); }
				if ( kind < 0 ) kind = 0;

				int end = Math.Min( subset.FirstIndex + subset.IndexCount, part.Indices.Length );
				for ( int i = subset.FirstIndex; i + 2 < end; i += 3 )
				{
					int a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
					if ( (uint)a >= part.Positions.Length || (uint)b >= part.Positions.Length || (uint)c >= part.Positions.Length ) continue;
					if ( FlipWinding ) (b, c) = (c, b);

					batch.Indices.Add( Map( batch, part, partIndex, a ) );
					batch.Indices.Add( Map( batch, part, partIndex, b ) );
					batch.Indices.Add( Map( batch, part, partIndex, c ) );

					collisionIndices.Add( collisionBase + a );
					collisionIndices.Add( collisionBase + b );
					collisionIndices.Add( collisionBase + c );
					collisionKinds.Add( (byte)kind );
					kindCounts[kind]++;
					partDrawn = true;
				}
			}

			// Collision indices point straight into the part, so its vertices go in whole or not at all.
			if ( !partDrawn ) continue;

			foreach ( var position in part.Positions )
			{
				var p = GameMount.ToScene( position );
				collisionVertices.Add( p );
				bounds = any ? bounds.AddPoint( p ) : new BBox( p, p );
				any = true;
			}
		}

		if ( !any ) return null;

		lock ( H.CreateLock )
		{
			var builder = Model.Builder.WithName( N );
			bool skinned = cgf.Bones.Count > 0 && cgf.Bones.Count <= 255 && cgf.SkinBones is not null && cgf.Parts.Count == 1;
			if ( skinned ) AddSkeleton( builder, cgf );

			foreach ( var (material, batch) in batches )
			{
				if ( batch.Indices.Count == 0 ) continue;

				var mesh = new Mesh( material );
				if ( skinned ) mesh.CreateVertexBuffer<SkinVertex>( batch.Vertices.Count, SkinVertex.Layout, Skin( batch, cgf ) );
				else mesh.CreateVertexBuffer<Vertex>( batch.Vertices.Count, batch.Vertices );
				mesh.CreateIndexBuffer( batch.Indices.Count, batch.Indices );
				mesh.Bounds = bounds;
				builder.AddMesh( mesh );
			}

			// The game keeps simpler versions of a model in files beside it, for showing it from further away.
			// They become this model's own levels of detail, each taking over at a distance that grows with its size.
			if ( !skinned && _keep is null && _file.Length > 4 )
			{
				float reach = MathF.Max( bounds.Size.Length, 40f );
				for ( int lod = 1; lod <= 3; lod++ )
				{
					string simpler = $"{_file[..^4]}_lod{lod}{_file[^4..]}";
					if ( !H.FileExists( simpler ) ) break;

					Dictionary<Material, Batch> coarse;
					try
					{
						coarse = DrawBatches( new CgfFile( H.ReadFile( simpler ) ) );
					}
					catch ( Exception )
					{
						break;
					}

					bool added = false;
					foreach ( var (material, batch) in coarse )
					{
						if ( batch.Indices.Count == 0 ) continue;

						var mesh = new Mesh( material );
						mesh.CreateVertexBuffer<Vertex>( batch.Vertices.Count, batch.Vertices );
						mesh.CreateIndexBuffer( batch.Indices.Count, batch.Indices );
						mesh.Bounds = bounds;
						builder.AddMesh( mesh, lod );
						added = true;
					}

					if ( !added ) break;
					builder.WithLodDistance( lod, reach * ( lod == 1 ? 9f : lod == 2 ? 20f : 40f ) );
				}
			}

			float length = MathF.Max( bounds.Size.x, MathF.Max( bounds.Size.y, bounds.Size.z ) ) / GameMount.Scale;
			if ( length > SceneryLength || _hollow )
			{
				var surfaces = kinds.Select( x => Surface.FindByName( x ) ?? Surface.FindByName( "default" ) ).ToList();
				if ( surfaces.Count > 0 && surfaces.All( x => x is not null ) )
				{
					foreach ( var surface in surfaces ) builder.AddSurface( surface );
					builder.AddCollisionMesh( collisionVertices, collisionIndices, collisionKinds );
				}
				else
				{
					builder.AddCollisionMesh( collisionVertices, collisionIndices );
				}
			}
			else
			{
				// A single solid shape is all of one stuff: whatever most of the thing is made of.
				if ( kinds.Count > 0 ) builder.WithSurface( kinds[kindCounts.IndexOf( kindCounts.Max() )] );
				builder.AddCollisionHull( HullPoints( collisionVertices ) );
				// A guess for when nothing says what it weighs: most things fill only a part of the box around them
				// and are hollow besides. Clamped so nothing is weightless or immovable.
				var size = bounds.Size / GameMount.Scale;
				builder.WithMass( Math.Clamp( size.x * size.y * size.z * 55f, 0.5f, 400f ) );
			}

			builder.AddTraceMesh( collisionVertices, collisionIndices );

			foreach ( var helper in cgf.Helpers )
			{
				if ( string.IsNullOrEmpty( helper.Name ) ) continue;
				builder.AddAttachment( helper.Name.ToLowerInvariant(), GameMount.ToScene( helper.Position ), HelperRotation( helper.Transform ), null );
			}

			return builder.Create();
		}
	}

	/// <summary>The triangles of a file's whole parts, gathered by material: what is drawn, with nothing for collision.</summary>
	Dictionary<Material, Batch> DrawBatches( CgfFile cgf )
	{
		var batches = new Dictionary<Material, Batch>();
		bool hasWhole = cgf.Parts.Any( x => !IsBrokenPart( x.NodeName ) );

		for ( int partIndex = 0; partIndex < cgf.Parts.Count; partIndex++ )
		{
			var part = cgf.Parts[partIndex];
			if ( hasWhole && IsBrokenPart( part.NodeName ) ) continue;

			foreach ( var subset in part.Subsets )
			{
				var material = H.LoadMaterial( _file, _material ?? cgf.MaterialName, subset.MaterialId );
				if ( material is null ) continue;

				if ( !batches.TryGetValue( material, out var batch ) ) batches[material] = batch = new Batch { Tinted = H.TintedByVertex( _file, _material ?? cgf.MaterialName, subset.MaterialId ), Bends = H.BentByVertex( _file, _material ?? cgf.MaterialName, subset.MaterialId ) };

				int end = Math.Min( subset.FirstIndex + subset.IndexCount, part.Indices.Length );
				for ( int i = subset.FirstIndex; i + 2 < end; i += 3 )
				{
					int a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
					if ( (uint)a >= part.Positions.Length || (uint)b >= part.Positions.Length || (uint)c >= part.Positions.Length ) continue;
					if ( FlipWinding ) (b, c) = (c, b);

					batch.Indices.Add( Map( batch, part, partIndex, a ) );
					batch.Indices.Add( Map( batch, part, partIndex, b ) );
					batch.Indices.Add( Map( batch, part, partIndex, c ) );
				}
			}
		}

		return batches;
	}

	/// <summary>Whether a part of a model belongs to its broken state rather than to the thing as it stands.</summary>
	public static bool IsBrokenPart( string node )
	{
		if ( string.IsNullOrEmpty( node ) ) return false;
		string name = node.TrimStart( '$' ).ToLowerInvariant();
		// Names the game marks with a dollar sign are never part of the thing as it stands.
		return node[0] == '$' || name.StartsWith( "piece" ) || name.StartsWith( "remain" );
	}

	static int Map( Batch batch, CgfFile.Part part, int partIndex, int index )
	{
		long key = ((long)partIndex << 32) | (uint)index;
		if ( batch.Remap.TryGetValue( key, out int mapped ) ) return mapped;

		var position = GameMount.ToScene( part.Positions[index] );
		var normal = part.Normals is not null && index < part.Normals.Length ? GameMount.ToSceneDirection( part.Normals[index] ) : Vector3.Up;
		var uv = part.TexCoords is not null && index < part.TexCoords.Length ? part.TexCoords[index] : default;

		// The way the pictures run across the surface, as the file has it. Without it any direction has to do.
		var tangent = new Vector4( Vector3.Cross( normal, MathF.Abs( normal.z ) > 0.9f ? Vector3.Forward : Vector3.Up ).Normal, 1f );
		if ( part.Tangents is not null && part.Tangents[index] is { W: not 0f } kept )
			tangent = new Vector4( GameMount.ToSceneDirection( new System.Numerics.Vector3( kept.X, kept.Y, kept.Z ) ), kept.W );
		var uv2 = new Vector2( uv.X, uv.Y );
		var texCoord = new Vector4( uv.X, uv.Y, 0f, 0f );

		mapped = batch.Vertices.Count;
		var vertex = new Vertex( position, normal, tangent, uv2 ) { TexCoord0 = texCoord };

		// Plants and worn things keep their shading here: darker towards the inside of a crown, in the creases of a wall.
		// Kept to grey, and never darker than a third, so a file that uses the colours for something else can't stain it.
		vertex.Color = Color32.White;
		if ( batch.Bends && part.Colors is not null && index < part.Colors.Length )
		{
			vertex.Color = part.Colors[index];
		}
		else if ( batch.Tinted && part.Colors is not null && index < part.Colors.Length )
		{
			var shade = part.Colors[index];
			byte grey = (byte)Math.Clamp( ( shade.r + shade.g + shade.b ) / 3, 85, 255 );
			vertex.Color = new Color32( grey, grey, grey, 255 );
		}

		batch.Vertices.Add( vertex );
		batch.Sources.Add( index );
		batch.Remap[key] = mapped;
		return mapped;
	}

	/// <summary>
	/// A convex hull doesn't need every vertex of a detailed model, and building one from thousands is slow.
	/// </summary>
	static List<Vector3> HullPoints( List<Vector3> vertices )
	{
		// Round things have nearly every vertex on their outside, more than a hull is allowed to have, and then
		// no hull is made at all. The furthest point in each of a fixed set of directions always gives a usable one.
		var points = new List<Vector3>( 26 );
		var low = vertices[0];
		var high = vertices[0];
		foreach ( var v in vertices ) { low = Vector3.Min( low, v ); high = Vector3.Max( high, v ); }

		for ( int x = -1; x <= 1; x++ )
		for ( int y = -1; y <= 1; y++ )
		for ( int z = -1; z <= 1; z++ )
		{
			if ( x == 0 && y == 0 && z == 0 ) continue;

			var direction = new Vector3( x, y, z );
			var furthest = vertices[0];
			float most = float.MinValue;
			foreach ( var v in vertices )
			{
				float along = Vector3.Dot( v, direction );
				if ( along > most ) { most = along; furthest = v; }
			}

			bool known = false;
			foreach ( var p in points ) if ( p.Distance( furthest ) < 0.05f ) { known = true; break; }
			if ( !known ) points.Add( furthest );
		}

		// Something flat or too simple for that gets a box around it, with a little thickness.
		var size = high - low;
		if ( points.Count < 6 || size.x < 1f || size.y < 1f || size.z < 1f )
		{
			var pad = new Vector3( size.x < 1f ? 0.5f : 0f, size.y < 1f ? 0.5f : 0f, size.z < 1f ? 0.5f : 0f );
			low -= pad;
			high += pad;
			points.Clear();
			for ( int i = 0; i < 8; i++ )
				points.Add( new Vector3( ( i & 1 ) == 0 ? low.x : high.x, ( i & 2 ) == 0 ? low.y : high.y, ( i & 4 ) == 0 ? low.z : high.z ) );
		}

		return points;
	}

	static Rotation HelperRotation( System.Numerics.Matrix4x4 m )
	{
		var forward = GameMount.ToSceneDirection( new System.Numerics.Vector3( m.M21, m.M22, m.M23 ) );
		var up = GameMount.ToSceneDirection( new System.Numerics.Vector3( m.M31, m.M32, m.M33 ) );
		if ( forward.LengthSquared < 1e-6f || up.LengthSquared < 1e-6f ) return Rotation.Identity;
		return Rotation.LookAt( forward.Normal, up.Normal );
	}
}

/// <summary>
/// One of the game's textures, decoded on demand.
/// </summary>
public sealed class TextureLoader : ResourceLoader<GameMount>
{
	readonly string _file;

	public TextureLoader( string file ) => _file = file;

	protected override object Load() => Host.LoadTexture( _file, _file.EndsWith( "_ddn.dds" ) || _file.EndsWith( "_bump.dds" ) );
}

/// <summary>
/// One sample out of a sound bank. Only the bank's header is read up front, the sample's data when it is first played.
/// </summary>
public sealed class SoundLoader : ResourceLoader<GameMount>
{
	readonly GameMount.SoundBank _bank;
	readonly FsbFile.Sample _sample;

	public SoundLoader( GameMount.SoundBank bank, FsbFile.Sample sample )
	{
		_bank = bank;
		_sample = sample;
	}

	protected override object Load()
	{
		var raw = _bank.Entry.ReadRange( _bank.File.DataStart + _sample.DataOffset, _sample.DataLength );
		var data = FsbFile.Decode( _sample, raw, out bool isMp3 );
		if ( data is null ) return null;

		return isMp3
			? SoundFile.FromMp3( Path, data, new SoundFile.LoadOptions { Loop = _sample.Looping } )
			: SoundFile.FromWav( Path, data, new SoundFile.LoadOptions { Loop = _sample.Looping } );
	}
}

/// <summary>
/// A spoken line. The game keeps each as a file of its own in an older kind of MPEG sound, which the engine's
/// own loading plays as it stands: measured against a separate decoding of the same line, it sounds the same.
/// </summary>
public sealed class SpokenLoader : ResourceLoader<GameMount>
{
	readonly string _file;

	public SpokenLoader( string file ) => _file = file;

	protected override object Load()
	{
		var data = Host.ReadFile( _file );
		return data is null ? null : SoundFile.FromMp3( Path, data, new SoundFile.LoadOptions { Loop = false } );
	}
}

/// <summary>
/// A music track, which the game ships as plain ogg.
/// </summary>
public sealed class MusicLoader : ResourceLoader<GameMount>
{
	readonly string _file;

	public MusicLoader( string file ) => _file = file;

	protected override object Load()
	{
		var data = Host.ReadFile( _file );
		return data is null ? null : SoundFile.FromOgg( Path, data, null );
	}
}
