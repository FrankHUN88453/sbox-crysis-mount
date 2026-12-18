using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;
using Sandbox.Mounting;
using N = System.Numerics;

namespace CrysisMount.Characters;

/// <summary>
/// One of the game's characters put together as one model: the body, and on its skeleton everything its
/// definition puts on it, with a few of the game's own animations to stand, walk and run with, and loose
/// limbs for when it falls.
/// </summary>
public sealed class CharacterLoader : ResourceLoader<GameMount>
{
	/// <summary>The bone a held weapon is put on.</summary>
	public const string HoldBone = "hold_R";

	readonly string _file;
	readonly string _only;

	/// <param name="file">The character definition.</param>
	/// <param name="only">One of its attachments, by name, to put on it alone; null for all of them.</param>
	public CharacterLoader( string file, string only = null )
	{
		_file = file;
		_only = only;
	}

	/// <summary>The mount relative path a character definition is listed at.</summary>
	public static string ModelPath( string cdf ) => PakFile.Normalize( cdf ) + ".vmdl";

	/// <summary>The mount relative path of a character with one of its attachments only on it.</summary>
	public static string ModelPath( string cdf, string only ) => PakFile.Normalize( cdf ) + "." + only + ".vmdl";

	/// <summary>
	/// The attachment a first person body (the game's *_fp3p.cdf) shows from the eye: scripts/entities/actor/
	/// player.lua, in UpdateDraw, hides all of them in first person and shows the lower body again.
	/// </summary>
	public const string FirstPersonPart = "lower_body";

	/// <summary>
	/// How fast the character moves through the world while an animation plays as made, in scene units a second,
	/// by model and animation name. Filled as models are built.
	/// </summary>
	public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, float> Speeds = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The animations a man of the game is given, from the shared database every human uses.</summary>
	static readonly (string Name, string File, bool Loop)[] HumanAnimations =
	{
		("idle", "relaxed/relaxed_idle_rifle_01", true),
		("walk", "combat/combat_walk_rifle_forward_slow_01", true),
		("run", "combat/combat_run_rifle_forward_fast_01", true),
		("sprint", "combat/combat_sprint_rifle_forward_01", true),
		("aim", "combat/combat_idle_rifle_01", true),
		("flinch", "combat/combat_flinch_rifle_01", false),
		("idle_pistol", "combat/combat_idle_pistol_01", true),
		("walk_pistol", "combat/combat_walk_pistol_forward_slow_01", true),
		("run_pistol", "combat/combat_run_pistol_forward_fast_01", true),
		("idle_nw", "relaxed/relaxed_idle_nw_01", true),
		("walk_nw", "relaxed/relaxed_walk_nw_forward_slow_01", true),
		("run_nw", "relaxed/relaxed_run_nw_forward_fast_01", true),
		("reload", "combat/combat_reloadfullchamberub_rifle_01", false),
		("reload_pistol", "combat/combat_reloadfullchamberub_pistol_01", false),
		("reload_shotgun", "combat/combat_reloadloopub_shotgun_01", true),
		// Held up by the throat by the suit's off hand.
		("grabbed", "special/grabbed_struggle_nw_01", true),
		// Crouched, as the player is when ducking.
		("crouch", "crouch/crouch_idle_rifle_01", true),
		("crouch_walk", "crouch/crouch_walk_rifle_forward_slow_01", true),
	};

	/// <summary>
	/// The upper body bent to aim up, down and to the sides, as the game lays it over the rest by where one looks
	/// (skeleton_male.chrparams, AimIK_Definition): fifteen poses, five across and three down, each its own file.
	/// </summary>
	static readonly (string Name, string File)[] HumanAimPoses =
	{
		("aimposes", "combat/combat_idleaimposes_rifle_01"),
		("crouch_aimposes", "crouch/crouch_idleaimposes_rifle_01"),
	};

	/// <summary>
	/// The game's reloads move only the upper body (it lays them over whatever the legs do): the rest of the body
	/// stands as in this pose meanwhile.
	/// </summary>
	static readonly Dictionary<string, string> UnderneathOf = new( StringComparer.OrdinalIgnoreCase )
	{
		["reload"] = "aim",
		["reload_pistol"] = "idle_pistol",
		["reload_shotgun"] = "aim",
	};

	static readonly string[] Feet = { "bip01 l foot", "bip01 r foot" };

	const string HumanDatabase = "animations/human/male/male.dba";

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

	/// <summary>The bones of the whole character: the body's, and any a worn part brings that the body hasn't.</summary>
	sealed class Skeleton
	{
		public readonly List<string> Names = new();
		public readonly List<int> Parents = new();
		public readonly List<N.Matrix4x4> World = new();
		public readonly List<uint> Controllers = new();
		readonly Dictionary<string, int> _byName = new( StringComparer.OrdinalIgnoreCase );

		public int Count => Names.Count;

		public int Find( string name ) => name is not null && _byName.TryGetValue( name, out int i ) ? i : -1;

		public int Add( string name, int parent, N.Matrix4x4 world, uint controller )
		{
			int found = Find( name );
			if ( found >= 0 ) return found;
			Names.Add( name );
			Parents.Add( parent );
			World.Add( world );
			Controllers.Add( controller );
			_byName[name] = Names.Count - 1;
			return Names.Count - 1;
		}

		/// <summary>Take in a file's bones, and say where each of them went.</summary>
		public int[] Merge( CgfFile cgf )
		{
			var map = new int[cgf.Bones.Count];
			for ( int i = 0; i < cgf.Bones.Count; i++ )
			{
				var bone = cgf.Bones[i];
				string name = string.IsNullOrEmpty( bone.Name ) ? $"bone{i}" : bone.Name.ToLowerInvariant();
				int parent = bone.Parent >= 0 && bone.Parent < i ? map[bone.Parent] : (Count > 0 ? 0 : -1);
				map[i] = Add( name, parent, bone.BoneToWorld, bone.ControllerId );
			}
			return map;
		}
	}

	sealed class Batch
	{
		public readonly List<SkinVertex> Vertices = new();
		public readonly List<int> Indices = new();
	}

	/// <summary>A vertex of the skin as it stands, kept to find what a pouch on the surface should follow.</summary>
	struct SkinPoint
	{
		public N.Vector3 Position;
		public byte B0, B1, B2, B3, W0, W1, W2, W3;
	}

	protected override object Load()
	{
		var definition = CharacterDefinition.Read( Host, _file );
		if ( definition is null ) return null;

		var bodyData = Host.ReadFile( definition.Model );
		if ( bodyData is null ) return null;
		var body = new CgfFile( bodyData );

		var skeleton = new Skeleton();
		var bodyMap = skeleton.Merge( body );

		var batches = new Dictionary<Material, Batch>();
		var surface = new List<SkinPoint>();
		var bounds = new BBox();
		bool any = false;

		Batch BatchFor( Material material )
		{
			if ( !batches.TryGetValue( material, out var batch ) ) batches[material] = batch = new Batch();
			return batch;
		}

		void Grow( Vector3 p )
		{
			bounds = any ? bounds.AddPoint( p ) : new BBox( p, p );
			any = true;
		}

		// The body, and the parts that bend with it, on the bones they are made for.
		void AddSkinned( CgfFile cgf, int[] map, string modelFile, string materialName )
		{
			if ( cgf.Parts.Count == 0 ) return;
			var part = cgf.Parts[0];
			bool weighted = cgf.SkinBones is not null && cgf.SkinWeights is not null && cgf.SkinBones.Length >= part.Positions.Length * 4;
			Span<int> weights = stackalloc int[4];

			foreach ( var subset in part.Subsets )
			{
				var material = Host.LoadMaterial( modelFile, Host.WornMaterial( modelFile, materialName, cgf.MaterialName ), subset.MaterialId );
				if ( material is null ) continue;
				var batch = BatchFor( material );
				var remap = new Dictionary<int, int>();

				int end = Math.Min( subset.FirstIndex + subset.IndexCount, part.Indices.Length );
				for ( int i = subset.FirstIndex; i + 2 < end; i += 3 )
				{
					int a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
					if ( (uint)a >= part.Positions.Length || (uint)b >= part.Positions.Length || (uint)c >= part.Positions.Length ) continue;

					foreach ( int index in new[] { a, b, c } )
					{
						if ( !remap.TryGetValue( index, out int mapped ) )
						{
							var vertex = MakeVertex( part, index, N.Quaternion.Identity, N.Vector3.Zero );
							if ( weighted )
							{
								int source = index * 4;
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

								int Bone( int k ) { int raw = cgf.SkinBones[source + k]; return (uint)raw < (uint)map.Length ? map[raw] : 0; }
								vertex.Bone0 = (byte)Bone( 0 ); vertex.Bone1 = (byte)Bone( 1 ); vertex.Bone2 = (byte)Bone( 2 ); vertex.Bone3 = (byte)Bone( 3 );
								vertex.Weight0 = (byte)weights[0]; vertex.Weight1 = (byte)weights[1]; vertex.Weight2 = (byte)weights[2]; vertex.Weight3 = (byte)weights[3];
							}
							else
							{
								vertex.Weight0 = 255;
							}

							mapped = batch.Vertices.Count;
							batch.Vertices.Add( vertex );
							remap[index] = mapped;
							Grow( vertex.Position );
							surface.Add( new SkinPoint
							{
								Position = part.Positions[index],
								B0 = vertex.Bone0, B1 = vertex.Bone1, B2 = vertex.Bone2, B3 = vertex.Bone3,
								W0 = vertex.Weight0, W1 = vertex.Weight1, W2 = vertex.Weight2, W3 = vertex.Weight3,
							} );
						}

						batch.Indices.Add( mapped );
					}
				}
			}
		}

		AddSkinned( body, bodyMap, definition.Model, definition.Material );

		// Parts that bend with the body: heads, hands, uniforms.
		foreach ( var attachment in definition.Attachments.Where( x => x.Skin && ( _only is null || x.Name == _only ) ) )
		{
			var data = Host.ReadFile( attachment.Binding );
			if ( data is null ) continue;
			try
			{
				var cgf = new CgfFile( data );
				AddSkinned( cgf, skeleton.Merge( cgf ), attachment.Binding, attachment.Material );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't put {attachment.Binding} on {_file}: {e.Message}" );
			}
		}

		// Stiff things: on a bone, or held at the nearest point of the skin.
		foreach ( var attachment in definition.Attachments.Where( x => !x.Skin && ( _only is null || x.Name == _only ) ) )
		{
			var data = Host.ReadFile( attachment.Binding );
			if ( data is null ) continue;

			CgfFile cgf;
			try { cgf = new CgfFile( data ); }
			catch ( Exception ) { continue; }

			SkinPoint follow = default;
			follow.W0 = 255;
			if ( attachment.Face && surface.Count > 0 )
			{
				float best = float.MaxValue;
				foreach ( var point in surface )
				{
					float d = N.Vector3.DistanceSquared( point.Position, attachment.Position );
					if ( d < best ) { best = d; follow = point; }
				}
			}
			else
			{
				int bone = skeleton.Find( attachment.BoneName?.ToLowerInvariant() );
				follow.B0 = (byte)Math.Max( 0, bone );
			}

			foreach ( var part in cgf.Parts )
			{
				if ( ModelLoader.IsBrokenPart( part.NodeName ) ) continue;

				foreach ( var subset in part.Subsets )
				{
					var material = Host.LoadMaterial( attachment.Binding, Host.WornMaterial( attachment.Binding, attachment.Material, cgf.MaterialName ), subset.MaterialId );
					if ( material is null ) continue;
					var batch = BatchFor( material );
					var remap = new Dictionary<int, int>();

					int end = Math.Min( subset.FirstIndex + subset.IndexCount, part.Indices.Length );
					for ( int i = subset.FirstIndex; i + 2 < end; i += 3 )
					{
						int a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
						if ( (uint)a >= part.Positions.Length || (uint)b >= part.Positions.Length || (uint)c >= part.Positions.Length ) continue;

						foreach ( int index in new[] { a, b, c } )
						{
							if ( !remap.TryGetValue( index, out int mapped ) )
							{
								var vertex = MakeVertex( part, index, attachment.Rotation, attachment.Position );
								vertex.Bone0 = follow.B0; vertex.Bone1 = follow.B1; vertex.Bone2 = follow.B2; vertex.Bone3 = follow.B3;
								vertex.Weight0 = follow.W0; vertex.Weight1 = follow.W1; vertex.Weight2 = follow.W2; vertex.Weight3 = follow.W3;
								mapped = batch.Vertices.Count;
								batch.Vertices.Add( vertex );
								remap[index] = mapped;
								Grow( vertex.Position );
							}

							batch.Indices.Add( mapped );
						}
					}
				}
			}
		}

		if ( !any || skeleton.Count == 0 ) return null;

		// Where a weapon is held: on the game's own weapon bone, or the right hand.
		int hand = skeleton.Find( "weapon_bone" );
		if ( hand < 0 ) hand = skeleton.Find( "bip01 r hand" );
		if ( hand >= 0 ) skeleton.Add( HoldBone, hand, skeleton.World[hand], 0 );

		if ( skeleton.Count > 255 )
		{
			Log.Warning( $"Crysis: {_file} has too many bones ({skeleton.Count})" );
			return null;
		}

		lock ( Host.CreateLock )
		{
			var builder = Model.Builder.WithName( Path );

			for ( int i = 0; i < skeleton.Count; i++ )
			{
				N.Matrix4x4.Decompose( skeleton.World[i], out _, out var rotation, out var position );
				builder.AddBone( skeleton.Names[i], GameMount.ToScene( position ), GameMount.ToSceneRotation( rotation ),
					skeleton.Parents[i] >= 0 ? skeleton.Names[skeleton.Parents[i]] : null );
			}

			foreach ( var (material, batch) in batches )
			{
				if ( batch.Indices.Count == 0 ) continue;
				var mesh = new Mesh( material );
				mesh.CreateVertexBuffer<SkinVertex>( batch.Vertices.Count, SkinVertex.Layout, batch.Vertices );
				mesh.CreateIndexBuffer( batch.Indices.Count, batch.Indices );
				mesh.Bounds = bounds;
				builder.AddMesh( mesh );
			}

			AddAnimations( builder, skeleton, definition );
			AddRagdoll( builder, skeleton );

			builder.WithEyePosition( new Vector3( 0f, 0f, bounds.Maxs.z * 0.93f ) );
			return builder.Create();
		}
	}

	static SkinVertex MakeVertex( CgfFile.Part part, int index, N.Quaternion rotation, N.Vector3 offset )
	{
		var p = N.Vector3.Transform( part.Positions[index], rotation ) + offset;
		var n = part.Normals is not null && index < part.Normals.Length ? N.Vector3.Transform( part.Normals[index], rotation ) : N.Vector3.UnitZ;
		var normal = GameMount.ToSceneDirection( n );
		var tangent = new Vector4( Vector3.Cross( normal, MathF.Abs( normal.z ) > 0.9f ? Vector3.Forward : Vector3.Up ).Normal, 1f );
		if ( part.Tangents is not null && index < part.Tangents.Length && part.Tangents[index] is { W: not 0f } kept )
			tangent = new Vector4( GameMount.ToSceneDirection( N.Vector3.Transform( new N.Vector3( kept.X, kept.Y, kept.Z ), rotation ) ), kept.W );
		var uv = part.TexCoords is not null && index < part.TexCoords.Length ? part.TexCoords[index] : default;

		return new SkinVertex
		{
			Position = GameMount.ToScene( p ),
			Normal = normal,
			Tangent = tangent,
			TexCoord = new Vector2( uv.X, uv.Y ),
		};
	}

	/// <summary>Which animations the character gets and where they come from.</summary>
	List<(string Name, DbaFile Database, DbaFile.Animation Animation, bool Loop)> FindAnimations( CharacterDefinition definition )
	{
		var found = new List<(string, DbaFile, DbaFile.Animation, bool)>();

		if ( definition.Model.Contains( "/human/" ) || definition.Model.Contains( "/heads/" ) )
		{
			var database = Host.LoadAnimations( HumanDatabase );
			if ( database is null ) return found;
			foreach ( var (name, file, loop) in HumanAnimations )
				if ( database.Animations.TryGetValue( $"animations/human/male/{file}.caf", out var animation ) ) found.Add( (name, database, animation, loop) );

			foreach ( var (name, file) in HumanAimPoses )
			{
				string path = $"animations/human/male/{file}.caf";
				var data = Host.ReadFile( path );
				if ( data is null ) continue;
				try
				{
					var poses = new DbaFile( data, path );
					if ( poses.Animations.TryGetValue( path, out var animation ) ) found.Add( (name, poses, animation, false) );
				}
				catch ( Exception e )
				{
					Log.Warning( $"Crysis: couldn't read {path}: {e.Message}" );
				}
			}
			return found;
		}

		// Anything else lists its own, beside its body file.
		var list = Host.ReadFile( definition.Model[..^4] + ".cal" );
		if ( list is null ) return found;

		string folder = "", tracks = null;
		var entries = new List<(string Name, string File)>();
		foreach ( var raw in System.Text.Encoding.ASCII.GetString( list ).Split( '\n' ) )
		{
			string line = raw.Trim();
			if ( line.Length == 0 || line.StartsWith( "//" ) || line.StartsWith( "--" ) ) continue;
			int equals = line.IndexOf( '=' );
			if ( equals <= 0 ) continue;
			string key = line[..equals].Trim(), value = line[(equals + 1)..].Trim();
			int space = value.IndexOfAny( new[] { ' ', '\t' } );
			if ( space > 0 ) value = value[..space];
			if ( key.Equals( "#filepath", StringComparison.OrdinalIgnoreCase ) ) folder = PakFile.Normalize( value ).TrimEnd( '/' ) + "/";
			else if ( key.Equals( "$TracksDatabase", StringComparison.OrdinalIgnoreCase ) ) tracks = value;
			else if ( key[0] != '#' && key[0] != '$' && key[0] != '_' && value.EndsWith( ".caf", StringComparison.OrdinalIgnoreCase ) ) entries.Add( (key.ToLowerInvariant(), PakFile.Normalize( value )) );
		}

		var shared = tracks is null ? null : Host.LoadAnimations( tracks );
		var taken = new HashSet<string>();
		foreach ( var (key, file) in entries )
		{
			string path = folder + file;
			DbaFile database = shared;
			DbaFile.Animation animation = null;
			if ( database is null || !database.Animations.TryGetValue( path, out animation ) )
			{
				// Kept in a file of its own, under the animations folder or beside the body.
				foreach ( var place in new[] { path, "animations/" + path[(path.IndexOf( "/animals/" ) is >= 0 and var at ? at + 1 : 0)..], definition.Model[..(definition.Model.LastIndexOf( '/' ) + 1)] + file } )
				{
					if ( !Host.FileExists( place ) ) continue;
					database = Host.LoadAnimations( place );
					animation = database?.Animations.Values.FirstOrDefault();
					if ( animation is not null ) break;
				}
			}

			if ( animation is null ) continue;

			// Named for what they do, so one animator can play any animal.
			string name = key.Contains( "idle" ) ? "idle"
				: key.Contains( "walk" ) || key.Contains( "swimslow" ) ? "walk"
				: key.Contains( "swimfast" ) && !key.Contains( "bite" ) ? "run"
				: key.Contains( "bite" ) ? "attack"
				: key;
			if ( !taken.Add( name ) )
			{
				name = key;
				if ( !taken.Add( name ) ) continue;
			}
			found.Add( (name, database, animation, name is "idle" or "walk" or "run") );
		}

		return found;
	}

	void AddAnimations( ModelBuilder builder, Skeleton skeleton, CharacterDefinition definition )
	{
		int count = skeleton.Count;
		var bindPosition = new N.Vector3[count];
		var bindRotation = new N.Quaternion[count];
		for ( int i = 0; i < count; i++ )
		{
			int parent = skeleton.Parents[i];
			var local = skeleton.World[i];
			if ( parent >= 0 && N.Matrix4x4.Invert( skeleton.World[parent], out var inverse ) ) local = skeleton.World[i] * inverse;
			if ( !N.Matrix4x4.Decompose( local, out _, out bindRotation[i], out bindPosition[i] ) )
			{
				bindRotation[i] = N.Quaternion.Identity;
				bindPosition[i] = local.Translation;
			}
		}

		// Where the feet stand at rest, to stand every animation on the same ground.
		float restFeet = float.MaxValue;
		foreach ( var foot in Feet )
			if ( skeleton.Find( foot ) is >= 0 and var at ) restFeet = MathF.Min( restFeet, skeleton.World[at].Translation.Z );

		var frame = new Transform[count];
		var posed = new (N.Vector3 Position, N.Quaternion Rotation)[count];
		var all = FindAnimations( definition );
		foreach ( var (name, database, animation, loop) in all )
		{
			int frames = Math.Clamp( animation.End - animation.Start + 1, 1, 900 );
			var sequence = builder.AddAnimation( name, 1f / animation.SecondsPerFrame ).WithLooping( loop );

			var under = UnderneathOf.TryGetValue( name, out var underName ) ? all.FirstOrDefault( x => x.Name == underName ) : default;

			void Pose( int f )
			{
				for ( int i = 0; i < count; i++ )
				{
					var position = bindPosition[i];
					var rotation = bindRotation[i];
					uint controller = skeleton.Controllers[i];
					if ( controller != 0 && !database.Sample( animation, controller, animation.Start + f, ref position, ref rotation ) && under.Animation is not null )
					{
						int underFrames = Math.Max( under.Animation.End - under.Animation.Start + 1, 1 );
						under.Database.Sample( under.Animation, controller, under.Animation.Start + f % underFrames, ref position, ref rotation );
					}
					posed[i] = (position, rotation);
				}
			}

			// Some of the game's animations keep the body lower than the ground the others stand on (its relaxed
			// stances): such a one is lifted, all through, by what puts its feet back where they stand at rest.
			float lift = 0f;
			if ( restFeet < float.MaxValue )
			{
				Pose( 0 );
				var world = new N.Matrix4x4[count];
				float feet = float.MaxValue;
				for ( int i = 0; i < count; i++ )
				{
					var m = N.Matrix4x4.CreateFromQuaternion( posed[i].Rotation ) * N.Matrix4x4.CreateTranslation( posed[i].Position );
					world[i] = skeleton.Parents[i] >= 0 ? m * world[skeleton.Parents[i]] : m;
				}
				foreach ( var foot in Feet )
					if ( skeleton.Find( foot ) is >= 0 and var at ) feet = MathF.Min( feet, world[at].Translation.Z );
				// Only a body sunk well into the ground: a crouch or a flinch keeps its feet down and needs nothing.
				if ( feet < float.MaxValue && restFeet - feet > 0.12f ) lift = restFeet - feet;
			}

			// The root carries the character forward through a walk; in a game the walking does that, so it stays put.
			// How far it would have gone says how fast the animation walks.
			N.Vector3 first = default, last = default;

			for ( int f = 0; f < frames; f++ )
			{
				Pose( f );
				for ( int i = 0; i < count; i++ )
				{
					var (position, rotation) = posed[i];

					if ( skeleton.Parents[i] < 0 )
					{
						if ( f == 0 ) first = position;
						last = position;
						position = new N.Vector3( bindPosition[i].X, bindPosition[i].Y, position.Z + lift );
					}

					frame[i] = new Transform( GameMount.ToScene( position ), GameMount.ToSceneRotation( rotation ) );
				}

				sequence.AddFrame( frame.AsSpan() );
			}

			float seconds = Math.Max( frames - 1, 1 ) * animation.SecondsPerFrame;
			float travelled = new N.Vector2( last.X - first.X, last.Y - first.Y ).Length() * GameMount.Scale;
			if ( travelled > 1f ) Speeds[$"{Path}|{name}"] = travelled / seconds;
		}
	}

	/// <summary>Loose limbs joined at the shoulders, hips, knees and elbows, for a body that has fallen.</summary>
	void AddRagdoll( ModelBuilder builder, Skeleton skeleton )
	{
		var limbs = new (string Bone, string End, string Parent, float Radius, float Mass)[]
		{
			("bip01 pelvis", "bip01 spine2", null, 0.13f, 18f),
			("bip01 spine2", "bip01 neck", "bip01 pelvis", 0.15f, 20f),
			("bip01 head", null, "bip01 spine2", 0.11f, 6f),
			("bip01 l upperarm", "bip01 l forearm", "bip01 spine2", 0.06f, 3f),
			("bip01 l forearm", "bip01 l hand", "bip01 l upperarm", 0.05f, 2f),
			("bip01 r upperarm", "bip01 r forearm", "bip01 spine2", 0.06f, 3f),
			("bip01 r forearm", "bip01 r hand", "bip01 r upperarm", 0.05f, 2f),
			("bip01 l thigh", "bip01 l calf", "bip01 pelvis", 0.08f, 9f),
			("bip01 l calf", "bip01 l foot", "bip01 l thigh", 0.06f, 5f),
			("bip01 r thigh", "bip01 r calf", "bip01 pelvis", 0.08f, 9f),
			("bip01 r calf", "bip01 r foot", "bip01 r thigh", 0.06f, 5f),
		};

		Transform World( int bone )
		{
			N.Matrix4x4.Decompose( skeleton.World[bone], out _, out var rotation, out var position );
			return new Transform( GameMount.ToScene( position ), GameMount.ToSceneRotation( rotation ) );
		}

		if ( limbs.Any( x => skeleton.Find( x.Bone ) < 0 ) ) return;

		var flesh = Surface.FindByName( "flesh" ) ?? Surface.FindByName( "default" );
		var bodies = new Dictionary<string, int>();
		int next = 0;
		foreach ( var limb in limbs )
		{
			int bone = skeleton.Find( limb.Bone );
			var world = World( bone );
			int endBone = limb.End is null ? -1 : skeleton.Find( limb.End );
			var end = endBone >= 0 ? world.PointToLocal( World( endBone ).Position ) : Vector3.Up * 0.18f * GameMount.Scale;
			// A head's own axis isn't known: its ball sits a little above the neck, straight up in the world.
			if ( endBone < 0 ) end = world.Rotation.Inverse * (Vector3.Up * 0.16f * GameMount.Scale);

			float radius = limb.Radius * GameMount.Scale;
			var along = end.Normal;
			var capsule = new Capsule( along * radius * 0.5f, end - along * radius * 0.5f, radius );
			builder.AddBody( limb.Mass, flesh, limb.Bone ).AddCapsule( capsule, null );
			bodies[limb.Bone] = next++;
		}

		foreach ( var limb in limbs )
		{
			if ( limb.Parent is null ) continue;
			var parentWorld = World( skeleton.Find( limb.Parent ) );
			var childWorld = World( skeleton.Find( limb.Bone ) );
			var frame1 = parentWorld.ToLocal( childWorld );
			builder.AddBallJoint( bodies[limb.Parent], bodies[limb.Bone], frame1, new Transform( Vector3.Zero, Rotation.Identity ), false )
				.WithSwingLimit( limb.Bone.Contains( "calf" ) || limb.Bone.Contains( "forearm" ) ? 70f : 50f )
				.WithTwistLimit( -25f, 25f );
		}
	}
}
