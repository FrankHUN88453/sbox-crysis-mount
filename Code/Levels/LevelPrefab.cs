using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount.Levels;

/// <summary>
/// Part of one of the game's levels as something to spawn: the ground around the level's starting point
/// and the objects the level places on it. What is read is the terrain's heights and the level's list of
/// placed objects. The plants and buildings kept in the compiled terrain file, water, lighting, scripts
/// and characters are not.
/// </summary>
public sealed class LevelPrefab : ResourceLoader<GameMount>
{
	/// <summary>How far from the starting point grass and other small ground cover is brought in, in metres.</summary>
	const float Reach = 500f;

	readonly string _level;

	LevelPrefab( string level ) => _level = level;

	public static int AddAll( GameMount mount, MountContext context )
	{
		var names = new List<string>();
		try
		{
			names.AddRange( mount.LevelNames() );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't list the levels: {e.Message}" );
		}

		foreach ( var name in names )
		{
			var loader = new LevelPrefab( name );
			loader.Tags.Add( "level" );
			context.Add( ResourceType.PrefabFile, $"levels/{name.ToLowerInvariant()}.prefab", loader );
		}

		return names.Count;
	}

	sealed class Placed
	{
		public System.Numerics.Vector3 Position;
		public System.Numerics.Quaternion Rotation = System.Numerics.Quaternion.Identity;
		public System.Numerics.Vector3 Scale = System.Numerics.Vector3.One;
		public string Model;
		public string Name;

		/// <summary>Whether the level means it to be pushed about rather than to stand fixed.</summary>
		public bool Loose;

		/// <summary>Degrees a second the level keeps it turning about the game's own axes; zero for nearly everything.</summary>
		public System.Numerics.Vector3 Spin;

		/// <summary>The game's own account of how it behaves, when it gives one.</summary>
		public PropInfo Info;

		/// <summary>What the level says it weighs, in kilograms; zero when it does not say.</summary>
		public float Mass;
	}

	protected override object Load()
	{
		TerrainFile terrain = null;
		XmlNode mission = null, levelData = null;

		using ( var pak = Host.OpenLevel( _level ) )
		{
			foreach ( var entry in pak.Entries )
			{
				try
				{
					if ( entry.Name == "terrain/terrain.dat" ) terrain = new TerrainFile( entry.Read() );
					else if ( entry.Name == "leveldata.xml" ) levelData = XmlNode.Parse( entry.Read() );
					else if ( mission is null && entry.Name.StartsWith( "mission_" ) && entry.Name.EndsWith( ".xml" ) ) mission = XmlNode.Parse( entry.Read() );
				}
				catch ( Exception e )
				{
					Log.Warning( $"Crysis: couldn't read {entry.Name} of {_level}: {e.Message}" );
				}
			}
		}

		var placed = mission is null ? new List<Placed>() : ReadObjects( mission );
		var centre = FindStart( mission, placed, terrain );
		float ground = terrain?.HeightAt( centre.X, centre.Y ) ?? centre.Z;
		var origin = new System.Numerics.Vector3( centre.X, centre.Y, ground );

		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", _level )
			.WithMetadata( "Group", Host.Title );

		using ( builder.Scope() )
		{
			var root = new GameObject( false, _level );

			// Somewhere to come back to after dying, at the level's own starting point.
			var start = new GameObject( root, true, "Start" );
			start.LocalPosition = Vector3.Up * 40f;
			start.AddComponent<SpawnPoint>();

			// The level's own lighting isn't read, and the map it replaces takes its lights with it:
			// a plain morning sun and some light from the sky stand in.
			// The level says what time of day it is and what colour its sun, sky and haze are then. Those numbers set
			// this engine's own sun, fill light and fog; where the level says nothing, a plain morning stands in.
			var settings = new Dictionary<string, XmlNode>( StringComparer.OrdinalIgnoreCase );
			if ( mission is not null )
			{
				foreach ( var variable in mission.Descendants( "Variable" ) )
					if ( variable.Get( "Name" ) is { Length: > 0 } key ) settings[key] = variable;
			}

			Color Shade( string name, Color fallback )
			{
				if ( !settings.TryGetValue( name, out var node ) ) return fallback;
				var parts = Numbers( node.Get( "Color" ) );
				return parts.Length == 3 ? new Color( parts[0], parts[1], parts[2] ) : fallback;
			}

			float Amount( string name, float fallback ) => settings.TryGetValue( name, out var node ) ? node.GetFloat( "Value", fallback ) : fallback;

			// The sun climbs from the horizon at six to overhead at noon; which way it lies comes from the level's sun vector.
			float hour = mission?.Descendants( "TimeOfDay" ).FirstOrDefault()?.GetFloat( "Time", 9f ) ?? 9f;
			float climb = Math.Clamp( MathF.Sin( ( hour - 6f ) / 12f * MathF.PI ), 0.15f, 1f );
			float height = MathF.Asin( climb );
			var lying = Numbers( mission?.Descendants( "Lighting" ).FirstOrDefault()?.Get( "SunVector" ) );
			// The vector points from the ground towards the sun; light travels the other way.
			var flat = lying.Length == 3 ? new System.Numerics.Vector2( -lying[0], -lying[1] ) : new System.Numerics.Vector2( -0.6f, 0.8f );
			flat = flat.Length() > 0.01f ? System.Numerics.Vector2.Normalize( flat ) : new System.Numerics.Vector2( -0.6f, 0.8f );
			var falls = new System.Numerics.Vector3( flat.X * MathF.Cos( height ), flat.Y * MathF.Cos( height ), -MathF.Sin( height ) );

			var sun = new GameObject( root, true, "Sun" );
			sun.LocalRotation = Rotation.LookAt( GameMount.ToSceneDirection( falls ) );
			var sunLight = sun.AddComponent<DirectionalLight>();
			sunLight.LightColor = Shade( "Sun color", new Color( 1f, 0.95f, 0.85f ) ) * Math.Clamp( Amount( "Sun color multiplier", 3.2f ), 1f, 6f );
			var skyShade = Shade( "Sky color", new Color( 0.42f, 0.6f, 0.79f ) ) * Math.Clamp( Amount( "Sky color multiplier", 0.3f ), 0.1f, 1f );
			// How much of the sky's light reaches into the shade is a setting of the level's own.
			float fill = Math.Clamp( mission?.Descendants( "TI_Diffuse" ).FirstOrDefault()?.GetFloat( "TODAmbient", 1f ) ?? 1f, 1f, 3.5f );
			skyShade *= fill;
			sunLight.SkyColor = skyShade;
			sunLight.Shadows = true;

			// Haze: the level's fog colour, thickening with distance up to where the level says its air ends.
			var haze = new GameObject( root, true, "Haze" ).AddComponent<GradientFog>();
			var low = Shade( "Fog color", new Color( 0.45f, 0.6f, 0.9f ) );
			var high = Shade( "Fog color (top)", low );
			var hazeShade = ( low + high ) * 0.5f;
			float thick = Math.Clamp( Amount( "Volumetric fog: Global density", 0.1f ), 0.02f, 0.6f );
			// Morning air over the sea is thick: lightened towards white, it closes in well before the far shore.
			hazeShade = Color.Lerp( hazeShade, Color.White, 0.35f );
			haze.Color = hazeShade.WithAlpha( Math.Clamp( 0.55f + thick * 2.5f, 0.5f, 0.95f ) );
			haze.StartDistance = 800f;
			haze.EndDistance = Math.Clamp( Amount( "Volumetric fog: Ramp end", 8000f ), 1500f, 12000f ) * GameMount.Scale * 0.2f;
			haze.FalloffExponent = 1.1f;
			haze.Height = Math.Clamp( Amount( "Volumetric fog: Atmosphere height", 800f ), 100f, 3000f ) * GameMount.Scale;
			haze.VerticalFalloffExponent = 1f;
			// Kept low, so that what faces away from the sun stays dark and distant slopes keep their shape.
			sun.AddComponent<AmbientLight>().Color = skyShade;

			// The game draws its sky from the time of day rather than from a picture; this engine's own day sky stands in.
			// It goes on an object of its own: on the sun's it would be tipped over with the sun.
			var sky = Material.Load( "materials/skybox/skybox_day_01.vmat" );
			if ( sky.IsValid() )
			{
				// Surroundings for the level's metals and glass to mirror.
			new GameObject( root, true, "Reflections" ).AddComponent<ReflectionSource>();

			var skyBox = new GameObject( root, true, "Sky" ).AddComponent<SkyBox2D>();
				skyBox.SkyMaterial = sky;
				skyBox.SkyIndirectLighting = true;
			}

			int sectors = 0;
			if ( terrain is not null )
			{
				var groundObject = new GameObject( root, true, "Ground" );
				foreach ( var model in BuildGround( terrain, levelData, origin, out sectors ) )
				{
					var piece = new GameObject( groundObject, true, "Ground" );
					piece.AddComponent<ModelRenderer>().Model = model;
					piece.AddComponent<ModelCollider>().Model = model;
				}

				AddSea( root, terrain, origin );
			}

			int count = 0;
			var things = new GameObject( root, true, "Objects" );
			foreach ( var item in placed )
			{
				var model = Model.Load( Host.AssetPath( GameMount.ModelPath( item.Model ) ) );
				if ( !model.IsValid() || model.IsError ) continue;

				var go = new GameObject( things, true, item.Name );
				go.LocalPosition = GameMount.ToScene( item.Position - origin );
				go.LocalRotation = GameMount.ToSceneRotation( item.Rotation );
				go.LocalScale = new Vector3( item.Scale.Y, item.Scale.X, item.Scale.Z );
				if ( AddParts( go, item.Model ) ) { count++; continue; }
				go.AddComponent<ModelRenderer>().Model = model;
				go.AddComponent<ModelCollider>().Model = model;

				// How the thing behaves is the game's own account of it: whether it can be moved and what it weighs,
				// what it takes to destroy and what happens then, whether it leaks when holed.
				var info = item.Info ?? new PropInfo();
				var extent = model.Bounds.Size * go.LocalScale;
				float longest = MathF.Max( extent.x, MathF.Max( extent.y, extent.z ) );
				bool movable = item.Info is null ? item.Loose : info.RigidBody;

				// Only models small enough to have a hull of their own can be set moving.
				if ( movable && longest < 230f )
				{
					var rigid = go.AddComponent<Rigidbody>();
					rigid.StartAsleep = true;

					// A stated weight is used as it is; a density is turned into one by how much room the thing takes up,
					// reckoning that it fills about a third of the box around it.
					float volume = extent.x * extent.y * extent.z / ( GameMount.Scale * GameMount.Scale * GameMount.Scale );
					float mass = info.Mass > 0f ? info.Mass : item.Mass > 0f ? item.Mass : info.Density > 0f ? info.Density * volume * 0.33f : 0f;
					if ( mass > 0f ) rigid.MassOverride = Math.Clamp( mass, 0.5f, 5000f );
					go.AddComponent<Items.Loose>();
				}

				if ( info.MaxLeaks > 0 )
				{
					var leaky = go.AddComponent<Items.Leaky>();
					leaky.MaxLeaks = info.MaxLeaks;
					leaky.Push = MathF.Max( info.LeakPush, 10f );
					leaky.Seconds = info.LeakSeconds;
					leaky.Effect = info.LeakEffect;
				}

				// It can be destroyed if the game gives it health, or if its model carries a broken state.
				bool carriesBroken = Host.BrokenParts( item.Model ).Count > 0;
				if ( info.Health > 0f || carriesBroken )
				{
					var breakable = go.AddComponent<Items.Breakable>();
					breakable.File = item.Model;
					breakable.Health = info.Health > 0f ? info.Health * DamageScale : Math.Clamp( extent.Length * 0.6f, 15f, 120f );
					breakable.Threshold = info.DamageThreshold * DamageScale;
					breakable.BulletProof = info.BulletProof;
					breakable.BlastProof = info.BlastProof;
					breakable.Explosive = info.Explodes && info.BlastRadius > 0.5f;
					breakable.BlastRadius = Math.Clamp( info.BlastRadius, 1f, 25f ) * GameMount.Scale;
					breakable.BlastDamage = info.BlastDamage * DamageScale;
					breakable.BlastEffect = info.BlastEffect;
					breakable.Fuse = info.BlastDelay;
					breakable.BurnEffect = info.BurnEffect;
					breakable.DebrisLife = info.DebrisLife;
					if ( info.DestroyedModel.Length > 0 && Host.FileExists( info.DestroyedModel ) )
						breakable.DestroyedModel = Host.AssetPath( GameMount.ModelPath( info.DestroyedModel ) );
				}

				// The game's axes seen through the axis swap: its forward is forward here, its right is the other way from left.
				if ( item.Spin != System.Numerics.Vector3.Zero )
					go.AddComponent<Items.Spinner>().Speed = new Vector3( item.Spin.Y, -item.Spin.X, item.Spin.Z );

				count++;
			}

			int plants = 0, fixtures = 0;
			if ( terrain is not null )
			{
				var models = new Dictionary<string, Model>();
				Model Find( string file )
				{
					if ( string.IsNullOrEmpty( file ) ) return null;

					// Pieces cut for this level live in its own archive.
					string name = PakFile.Normalize( file );
					if ( name.StartsWith( "%level%/" ) ) name = $"levels/{_level.ToLowerInvariant()}/{name[8..]}";
					if ( models.TryGetValue( name, out var known ) ) return known;

					Model loaded = null;
					if ( Host.FileExists( name ) && !IsHelper( name ) )
					{
						loaded = Model.Load( Host.AssetPath( GameMount.ModelPath( name ) ) );
						if ( !loaded.IsValid() || loaded.IsError ) loaded = null;
					}

					models[name] = loaded;
					return loaded;
				}

				var fixed_ = new GameObject( root, true, "Fixtures" );
				foreach ( var fixture in terrain.Fixtures )
				{
					if ( fixture.Kind < 0 || fixture.Kind >= terrain.FixtureModels.Count ) continue;

					string file = terrain.FixtureModels[fixture.Kind];
					if ( file.Contains( "shadowproxy", StringComparison.OrdinalIgnoreCase ) || file.Contains( "lightshapes", StringComparison.OrdinalIgnoreCase ) ) continue;

					// Blocks the level's makers placed only to stop the player wear a material that marks them as never drawn.
					string worn = fixture.Material >= 0 && fixture.Material < terrain.FixtureMaterials.Count ? terrain.FixtureMaterials[fixture.Material] : "";
					if ( worn.Contains( "collision_proxy", StringComparison.OrdinalIgnoreCase ) || worn.Contains( "nodraw", StringComparison.OrdinalIgnoreCase ) ) continue;

					var model = Find( file );
					if ( model is null ) continue;

					float sx = fixture.AxisX.Length(), sy = fixture.AxisY.Length(), sz = fixture.AxisZ.Length();
					if ( sx < 0.0001f || sy < 0.0001f || sz < 0.0001f ) continue;

					var x = fixture.AxisX / sx;
					var y = fixture.AxisY / sy;
					var z = fixture.AxisZ / sz;
					var turn = System.Numerics.Quaternion.CreateFromRotationMatrix( new System.Numerics.Matrix4x4(
						x.X, x.Y, x.Z, 0f,
						y.X, y.Y, y.Z, 0f,
						z.X, z.Y, z.Z, 0f,
						0f, 0f, 0f, 1f ) );

					var go = new GameObject( fixed_, true, System.IO.Path.GetFileNameWithoutExtension( file ) );
					go.LocalPosition = GameMount.ToScene( fixture.Position - origin );
					go.LocalRotation = GameMount.ToSceneRotation( turn );
					go.LocalScale = new Vector3( sy, sx, sz );
					fixtures++;
					if ( AddParts( go, file ) ) continue;
					var shown = go.AddComponent<ModelRenderer>();
					shown.Model = model;
					// Something big enough to walk into, yet small enough that its usual model is one solid shape,
					// gets a shape with its doorways open: it stands fixed here and never needs pushing.
					var walls = model;
					float longest = MathF.Max( model.Bounds.Size.x, MathF.Max( model.Bounds.Size.y, model.Bounds.Size.z ) ) / GameMount.Scale;
					if ( longest > 1.8f && longest <= 6f ) walls = Host.LoadHollow( file ) ?? model;
					go.AddComponent<ModelCollider>().Model = walls;

					// A level can dress a thing in another material than its own: the same rock grey on one beach,
					// coral on another. Done where the thing has a single material to swap.
					if ( worn.Length > 0 && model.Materials.Count() == 1 && Host.FileExists( PakFile.Normalize( worn ) + ".mtl" ) )
					{
						var dress = go.AddComponent<LevelDress>();
						dress.File = PakFile.Normalize( file );
						dress.Material = worn;
					}

					if ( Host.BrokenParts( file ).Count > 0 )
					{
						var breakable = go.AddComponent<Items.Breakable>();
						breakable.File = PakFile.Normalize( file );
						breakable.Health = Math.Clamp( ( model.Bounds.Size * go.LocalScale ).Length * 0.6f, 20f, 160f );
					}
				}

				var growth = new GameObject( root, true, "Plants" );
				growth.AddComponent<DistanceCuller>();

				// Plants are gathered into groups by where they stand and how far off they are worth drawing.
				var groups = new Dictionary<(int, int, int), GameObject>();
				GameObject Group( System.Numerics.Vector3 position, string file, Model model )
				{
					float tall = model.Bounds.Size.z;
					bool cover = file.Contains( "/ground_plants/", StringComparison.OrdinalIgnoreCase );
					int kind = cover ? 0 : tall < 150f && !file.Contains( "/rocks/", StringComparison.OrdinalIgnoreCase ) ? 1 : 2;
					float cell = kind == 2 ? 96f : 48f;
					var key = ((int)MathF.Floor( position.X / cell ), (int)MathF.Floor( position.Y / cell ), kind);
					if ( groups.TryGetValue( key, out var found ) ) return found;

					found = new GameObject( growth, true, kind == 0 ? "Ground cover" : kind == 1 ? "Bushes" : "Trees" );
					found.Tags.Add( kind == 0 ? DistanceCuller.NearTag : kind == 1 ? DistanceCuller.MidTag : DistanceCuller.FarTag );
					groups[key] = found;
					return found;
				}
				foreach ( var plant in terrain.Plants )
				{
					if ( plant.Kind >= terrain.PlantModels.Count ) continue;

					string file = terrain.PlantModels[plant.Kind];

					// Grass and other small ground cover is by far the most numerous; it is only kept near the start.
					if ( file.Contains( "/ground_plants/", StringComparison.OrdinalIgnoreCase ) && Flat( plant.Position - origin ) > Reach ) continue;
					var model = Find( file );
					if ( model is null ) continue;

					var go = new GameObject( Group( plant.Position, file, model ), true, System.IO.Path.GetFileNameWithoutExtension( file ) );
					go.LocalPosition = GameMount.ToScene( plant.Position - origin );
					go.LocalRotation = Rotation.FromYaw( plant.Angle );

					// Grass and other ground cover is made flat and wide; laid level on a slope one side of it hangs
					// in the air. It is tipped to lie along the ground it stands on.
					if ( file.Contains( "/ground_plants/", StringComparison.OrdinalIgnoreCase ) )
					{
						const float Span = 2.5f;
						float? left = terrain.HeightAt( plant.Position.X - Span, plant.Position.Y ), right = terrain.HeightAt( plant.Position.X + Span, plant.Position.Y );
						float? back = terrain.HeightAt( plant.Position.X, plant.Position.Y - Span ), front = terrain.HeightAt( plant.Position.X, plant.Position.Y + Span );
						if ( left is not null && right is not null && back is not null && front is not null )
						{
							var slope = System.Numerics.Vector3.Normalize( new System.Numerics.Vector3( left.Value - right.Value, back.Value - front.Value, 2f * Span ) );
							var up = GameMount.ToSceneDirection( slope );
							var ahead = Rotation.FromYaw( plant.Angle ).Forward;
							ahead = ( ahead - up * Vector3.Dot( ahead, up ) ).Normal;
							if ( up.z > 0.5f && ahead.LengthSquared > 0.5f ) go.LocalRotation = Rotation.LookAt( ahead, up );
						}
					}
					go.LocalScale = plant.Scale <= 0f ? 1f : plant.Scale;
					go.AddComponent<ModelRenderer>().Model = model;

					// Only what would stop a person gets something solid: trunks and rocks, not grass and leaves.
					if ( file.Contains( "/trees/" ) || file.Contains( "/rocks/" ) )
						go.AddComponent<ModelCollider>().Model = model;
					plants++;
				}
			}

			Log.Info( $"Crysis: level {_level}: {sectors} ground sectors, {fixtures} fixtures, {plants} plants and {count} of {placed.Count} placed objects" );
		}

		return builder.Create();
	}

	/// <summary>
	/// Slabs a level's makers cut to block sound, sight or movement are stored like its building pieces,
	/// but are given no material of their own and are never meant to be seen.
	/// </summary>
	bool IsHelper( string file )
	{
		if ( !file.StartsWith( "levels/" ) ) return false;

		try
		{
			var data = Host.ReadFile( file );
			if ( data is null ) return true;

			string material = new CgfFile( data ).MaterialName ?? "";
			return material.Length == 0 || material.Equals( "Default", StringComparison.OrdinalIgnoreCase );
		}
		catch ( Exception )
		{
			return true;
		}
	}

	static float Flat( System.Numerics.Vector3 v ) => MathF.Sqrt( v.X * v.X + v.Y * v.Y );

	/// <summary>
	/// Where the level begins: its first spawn point that stands on the ground, or failing that the middle of its objects.
	/// </summary>
	static System.Numerics.Vector3 FindStart( XmlNode mission, List<Placed> placed, TerrainFile terrain )
	{
		if ( mission is not null )
		{
			System.Numerics.Vector3? fallback = null;
			foreach ( var entity in mission.Descendants( "Entity" ) )
			{
				if ( entity.Get( "EntityClass" ) != "SpawnPoint" ) continue;

				var position = Vector( entity.Get( "Pos" ), System.Numerics.Vector3.Zero );
				fallback ??= position;

				// Spawn points inside aircraft or cut scenes hang far above the terrain.
				float? ground = terrain?.HeightAt( position.X, position.Y );
				if ( ground is null || MathF.Abs( position.Z - ground.Value ) < 4f ) return position;
			}

			if ( fallback is not null ) return fallback.Value;
		}

		if ( placed.Count > 0 )
		{
			var sum = System.Numerics.Vector3.Zero;
			foreach ( var item in placed ) sum += item.Position;
			return sum / placed.Count;
		}

		float middle = ( terrain?.WorldSize ?? 0f ) * 0.5f;
		return new System.Numerics.Vector3( middle, middle, 0f );
	}

	/// <summary>
	/// Every object the level places that says which model it is, directly or through the game's library of object kinds.
	/// </summary>
	List<Placed> ReadObjects( XmlNode mission )
	{
		var libraries = new Dictionary<string, Dictionary<string, string>>( StringComparer.OrdinalIgnoreCase );
		var found = new List<Placed>();

		// The level's script keeps some objects turning: it names the object and gives degrees a second about each axis.
		var turning = new Dictionary<string, System.Numerics.Vector3>( StringComparer.OrdinalIgnoreCase );
		foreach ( var node in mission.Descendants( "Node" ) )
		{
			if ( node.Get( "Class" ) != "Movement:RotateEntity" || node.Get( "EntityGUID_64" ) is not { Length: > 0 } who ) continue;
			var inputs = node.Child( "Inputs" );
			if ( inputs is null || inputs.Get( "Paused", "0" ) != "0" ) continue;
			turning[who] = Vector( inputs.Get( "Speed" ), System.Numerics.Vector3.Zero );
		}

		foreach ( var entity in mission.Descendants( "Entity" ) )
		{
			string model = entity.Get( "Geometry" ) ?? entity.Child( "Properties" )?.Get( "object_Model" );
			float kindMass = 0f;
			PropInfo kindInfo = null;

			if ( string.IsNullOrEmpty( model ) )
			{
				string kind = entity.Get( "Archetype" );
				int dot = kind?.IndexOf( '.' ) ?? -1;
				if ( dot > 0 )
				{
					string library = kind[..dot];
					if ( !libraries.TryGetValue( library, out var kinds ) )
						libraries[library] = kinds = ReadLibrary( library );
					kinds.TryGetValue( kind[( dot + 1 )..], out model );
					_kindMasses.TryGetValue( kind, out kindMass );
					_kindInfo.TryGetValue( kind, out kindInfo );
				}
			}

			if ( string.IsNullOrEmpty( model ) || !Host.FileExists( model ) ) continue;
			if ( !model.EndsWith( ".cgf", StringComparison.OrdinalIgnoreCase ) && !model.EndsWith( ".cga", StringComparison.OrdinalIgnoreCase ) ) continue;

			var item = new Placed
			{
				Name = entity.Get( "Name", "Object" ),
				Model = model,
				Position = Vector( entity.Get( "Pos" ), System.Numerics.Vector3.Zero ),
				Scale = Vector( entity.Get( "Scale" ), System.Numerics.Vector3.One ),
				Loose = entity.Get( "EntityClass" ) is "RigidBodyEx" or "PressurizedObject" or "BasicEntity" or "DestroyableObject",
				Mass = entity.Child( "Properties" )?.Child( "Physics" )?.GetFloat( "Mass", 0f ) ?? 0f,
			};

			// What a thing weighs is usually said once, for its kind, rather than each place it stands.
			if ( item.Mass <= 0f ) item.Mass = kindMass;
			if ( entity.Get( "EntityGuid" ) is { Length: > 0 } guid && turning.TryGetValue( guid, out var spin ) ) item.Spin = spin;

			// The kind of object says how it behaves; the placed object may overrule parts of that.
			var own = entity.Child( "Properties" );
			if ( kindInfo is not null || own is not null ) item.Info = PropInfo.Read( own, kindInfo );

			// Rotations are written with the scalar part first.
			var q = Numbers( entity.Get( "Rotate" ) );
			if ( q.Length == 4 ) item.Rotation = new System.Numerics.Quaternion( q[1], q[2], q[3], q[0] );

			found.Add( item );
		}

		return found;
	}

	/// <summary>Weights the game gives its kinds of object, by the full name of the kind.</summary>
	readonly Dictionary<string, float> _kindMasses = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, PropInfo> _kindInfo = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The game counts damage and health on a larger scale than weapons deal here; both are brought down alike.</summary>
	const float DamageScale = 0.35f;

	Dictionary<string, string> ReadLibrary( string library )
	{
		var kinds = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		try
		{
			var data = Host.ReadFile( $"libs/entityarchetypes/{library.ToLowerInvariant()}.xml" );
			var root = data is null ? null : XmlNode.Parse( data );
			if ( root is null ) return kinds;

			foreach ( var kind in root.Descendants( "EntityPrototype" ) )
			{
				string model = kind.Child( "Properties" )?.Get( "object_Model" );
				string name = kind.Get( "Name" );
				if ( !string.IsNullOrEmpty( model ) && !string.IsNullOrEmpty( name ) ) kinds[name] = model;

				if ( !string.IsNullOrEmpty( name ) && kind.Child( "Properties" ) is { } described )
				{
					var info = PropInfo.Read( described );
					_kindInfo[$"{library}.{name}"] = info;

					// Kinds that name their model in another way than the usual one are found through this too.
					if ( string.IsNullOrEmpty( model ) && info.Model.Length > 0 ) kinds[name] = info.Model;
				}

				float mass = kind.Child( "Properties" )?.Child( "Physics" )?.GetFloat( "Mass", 0f ) ?? 0f;
				if ( mass > 0f && !string.IsNullOrEmpty( name ) ) _kindMasses[$"{library}.{name}"] = mass;
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't read the {library} object kinds: {e.Message}" );
		}

		return kinds;
	}

	/// <summary>
	/// The level keeps the colour of its ground as a grid of square pictures, each covering an equal part of the
	/// terrain. The ground is built to match: one model for each picture's square, wearing that picture, with the
	/// same triangles to walk on. Squares wholly under the sea are left out.
	/// </summary>
	List<Model> BuildGround( TerrainFile terrain, XmlNode levelData, System.Numerics.Vector3 origin, out int sectors )
	{
		// The level lists its kinds of ground in the order the terrain numbers them, each with the material
		// whose picture gives that ground its grain up close.
		var grains = new Dictionary<int, (string Material, float Scale)>();
		var treads = new Dictionary<int, string>();
		var types = levelData?.Child( "SurfaceTypes" );
		if ( types is not null )
		{
			foreach ( var type in types.ChildrenNamed( "SurfaceType" ) )
			{
				int id = type.GetInt( "SurfaceTypeID", grains.Count );
				grains[id] = (type.Get( "DetailMaterial" ) ?? "", MathF.Max( type.GetFloat( "DetailScaleX", 1f ), 0.1f ));
				treads[id] = Tread( type.Get( "Name", "" ) + " " + type.Get( "DetailMaterial", "" ) );
			}
		}

		// The colour pictures hold light as it is measured, not as a screen shows it; this table converts.
		var screen = new byte[256];
		for ( int i = 0; i < 256; i++ ) screen[i] = (byte)MathF.Round( 255f * MathF.Pow( i / 255f, 1f / 2.2f ) );

		sectors = 0;
		var models = new List<Model>();

		var entries = new Dictionary<(int, int), PakFile.Entry>();
		int across = 0;
		PakFile pictures = null;
		try
		{
			pictures = Host.OpenLevel( _level, "terraintexture.pak" );
			if ( pictures is not null )
			{
				foreach ( var entry in pictures.Entries )
				{
					// Named tile<row>_<column>.raw
					string name = entry.Name;
					if ( !name.StartsWith( "tile" ) || !name.EndsWith( ".raw" ) ) continue;
					var parts = name[4..^4].Split( '_' );
					if ( parts.Length != 2 || !int.TryParse( parts[0], out int a ) || !int.TryParse( parts[1], out int b ) ) continue;
					entries[(a, b)] = entry;
					across = Math.Max( across, Math.Max( a, b ) + 1 );
				}
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't open the ground colour of {_level}: {e.Message}" );
		}

		if ( across == 0 ) across = 8;
		float square = terrain.WorldSize / across;

		// Sectors grouped by the square they lie in. The pictures are laid out with the two ground directions
		// swapped: the first number of a picture's name counts along y.
		var groups = new Dictionary<(int Row, int Column), List<TerrainFile.Sector>>();
		foreach ( var sector in terrain.Sectors )
		{
			float highest = float.MinValue;
			foreach ( float h in sector.Heights ) highest = MathF.Max( highest, h );
			var key = ((int)( ( sector.Y + 1f ) / square ), (int)( ( sector.X + 1f ) / square ));
			if ( !groups.TryGetValue( key, out var list ) ) groups[key] = list = new List<TerrainFile.Sector>();
			list.Add( sector );
		}

		// Earth and plants are redder than they are blue; pictures that say otherwise have their channels the other way round.
		// What it sounds like to walk on each kind of ground, in this engine's terms.
		var underfoot = new List<string>();
		var sounds = new List<Surface>();
		byte Sound( int surface )
		{
			string name = treads.TryGetValue( surface, out var known ) ? known : "dirt";
			int at = underfoot.IndexOf( name );
			if ( at >= 0 ) return (byte)at;

			var found = Surface.FindByName( name ) ?? Surface.FindByName( "dirt" ) ?? Surface.FindByName( "default" );
			if ( found is null ) return 0;
			underfoot.Add( name );
			sounds.Add( found );
			return (byte)( sounds.Count - 1 );
		}

		// Earth and plants are redder than they are blue; pictures that say otherwise have their channels the other
		// way round. Decided once for the level, from the first picture with enough green in it to tell.
		bool? swap = null;
		foreach ( var picture in entries.Values.OrderByDescending( x => x.Size ) )
		{
			try
			{
				var data = picture.Read();
				long red = 0, blue = 0, green = 0;
				for ( int i = 8; i + 2 < data.Length; i += 3 * 97 )
				{
					if ( data[i + 1] <= data[i] || data[i + 1] <= data[i + 2] ) continue;
					red += data[i];
					blue += data[i + 2];
					green++;
				}

				if ( green > 500 ) { swap = blue > red; break; }
			}
			catch ( Exception )
			{
			}
		}

		try
		{
			foreach ( var (key, list) in groups )
			{
				Texture cover = null;
				if ( entries.TryGetValue( key, out var picture ) )
				{
					try
					{
						var data = picture.Read();
						int n = (int)Math.Round( Math.Sqrt( ( data.Length - 8 ) / 3 ) );
						if ( n > 0 && 8 + n * n * 3 <= data.Length )
						{
							if ( swap is null && n >= 512 )
							{
								// Only where the picture is green is it surely land: sea would tip the count the wrong way.
								long red = 0, blue = 0, green = 0;
								for ( int i = 8; i + 2 < data.Length; i += 3 * 97 )
								{
									if ( data[i + 1] <= data[i] || data[i + 1] <= data[i + 2] ) continue;
									red += data[i];
									blue += data[i + 2];
									green++;
								}

								if ( green > 500 ) swap = blue > red;

							}

							bool flip = swap ?? false;
							var pixels = new byte[n * n * 4];
							for ( int i = 0, o = 8; i < pixels.Length; i += 4, o += 3 )
							{
								pixels[i] = screen[data[flip ? o + 2 : o]];
								pixels[i + 1] = screen[data[o + 1]];
								pixels[i + 2] = screen[data[flip ? o : o + 2]];
								pixels[i + 3] = 255;
							}

							lock ( Host.CreateLock )
							{
								cover = Texture.Create( n, n, ImageFormat.RGBA8888 )
									.WithName( Host.AssetPath( $"levels/{_level.ToLowerInvariant()}_cover_{key.Row}_{key.Column}" ) )
									.WithData( pixels )
									.WithMips()
									.Finish();
							}
						}
					}
					catch ( Exception e )
					{
						Log.Warning( $"Crysis: couldn't read ground picture {key.Row}_{key.Column} of {_level}: {e.Message}" );
					}
				}

				// One mesh for each kind of ground in the square, so each can wear its own grain.
				var layers = new Dictionary<int, (List<Vertex> Vertices, List<int> Indices)>();
				var solid = new List<Vector3>();
				var solidIndices = new List<int>();
				var solidSounds = new List<byte>();
				var looks = new Dictionary<int, (Texture Color, Texture Relief, float Period)>();
				var bounds = new BBox();
				bool any = false;
				float squareX = key.Column * square, squareY = key.Row * square;

				foreach ( var sector in list )
				{
					int n = sector.Samples;
					float step = terrain.SectorSize / ( n - 1 );
					if ( !layers.TryGetValue( sector.Surface, out var layer ) )
						layers[sector.Surface] = layer = (new List<Vertex>(), new List<int>());
					int first = layer.Vertices.Count, firstSolid = solid.Count;

					// Where the kind of ground has a picture and a relief of its own, those are laid over it every couple
					// of metres and the colour picture of the whole square only tints them.
					if ( !looks.TryGetValue( sector.Surface, out var look ) )
					{
						look = (null, null, 2.5f);
						if ( cover is not null && grains.TryGetValue( sector.Surface, out var described ) && described.Material.Length > 0
							&& Host.LoadSurfaceTextures( described.Material, out var own, out var relief ) )
							look = (own, relief, 2.5f / described.Scale);
						looks[sector.Surface] = look;
					}
					byte tread = Sound( sector.Surface );

					for ( int ix = 0; ix < n; ix++ )
					{
						for ( int iy = 0; iy < n; iy++ )
						{
							float x = sector.X + ix * step, y = sector.Y + iy * step;
							float height = sector.Heights[ix * n + iy];

							// The slope from the neighbouring samples gives the direction the ground faces.
							float left = sector.Heights[Math.Max( ix - 1, 0 ) * n + iy], right = sector.Heights[Math.Min( ix + 1, n - 1 ) * n + iy];
							float back = sector.Heights[ix * n + Math.Max( iy - 1, 0 )], front = sector.Heights[ix * n + Math.Min( iy + 1, n - 1 )];
							var normal = System.Numerics.Vector3.Normalize( new System.Numerics.Vector3( ( left - right ) / ( 2f * step ), ( back - front ) / ( 2f * step ), 1f ) );

							var position = GameMount.ToScene( new System.Numerics.Vector3( x, y, height ) - origin );
							var facing = GameMount.ToSceneDirection( normal );
							var along = GameMount.ToSceneDirection( System.Numerics.Vector3.Normalize( new System.Numerics.Vector3( 1f, 0f, ( right - left ) / ( 2f * step ) ) ) );

							// Inside a picture the directions are swapped too: across is y, down is x.
							var uv = new Vector2( Math.Clamp( ( y - squareY ) / square, 0f, 1f ), Math.Clamp( ( x - squareX ) / square, 0f, 1f ) );
							if ( look.Color is null )
							{
								layer.Vertices.Add( new Vertex( position, facing, new Vector4( along, 1f ), uv ) );
							}
							else
							{
								var vertex = new Vertex( position, facing, new Vector4( along, -1f ), new Vector2( ( x - squareX ) / look.Period, ( y - squareY ) / look.Period ) );
								vertex.TexCoord1 = new Vector4( uv.x, uv.y, 0f, 0f );
								layer.Vertices.Add( vertex );
							}
							solid.Add( position );

							if ( !any ) { bounds = new BBox( position, position ); any = true; }
							else bounds = bounds.AddPoint( position );
						}
					}

					for ( int ix = 0; ix < n - 1; ix++ )
					{
						for ( int iy = 0; iy < n - 1; iy++ )
						{
							int a = ix * n + iy, b = ( ix + 1 ) * n + iy, c = ix * n + iy + 1, d = ( ix + 1 ) * n + iy + 1;
							foreach ( int corner in new[] { a, b, c, b, d, c } )
							{
								layer.Indices.Add( first + corner );
								solidIndices.Add( firstSolid + corner );
							}

							solidSounds.Add( tread );
							solidSounds.Add( tread );
						}
					}

					sectors++;
				}

				if ( !any ) continue;

				string name = $"levels/{_level.ToLowerInvariant()}_ground_{key.Row}_{key.Column}";
				var materials = new Dictionary<int, Material>();
				foreach ( var surface in layers.Keys )
				{
					Texture grain = null;
					float repeats = 0f;
					if ( grains.TryGetValue( surface, out var kind ) && kind.Material.Length > 0 )
					{
						grain = Host.LoadGrain( kind.Material );

						// The grain repeats every couple of metres; the colour picture spans the whole square once.
						repeats = square / ( 2.5f / kind.Scale );
					}

					materials[surface] = looks.TryGetValue( surface, out var rich ) && rich.Color is not null
						? Host.CreateGroundMaterial( $"{name}_{surface}", rich.Color, rich.Relief, cover )
						: Host.CreateColorMaterial( $"{name}_{surface}", cover, grain, repeats );
				}

				lock ( Host.CreateLock )
				{
					var builder = Model.Builder.WithName( Host.AssetPath( name + ".vmdl" ) );
					foreach ( var (surface, layer) in layers )
					{
						if ( layer.Indices.Count == 0 ) continue;

						var mesh = new Mesh( materials[surface] );
						mesh.CreateVertexBuffer<Vertex>( layer.Vertices.Count, layer.Vertices );
						mesh.CreateIndexBuffer( layer.Indices.Count, layer.Indices );
						mesh.Bounds = bounds;
						builder.AddMesh( mesh );
					}

					if ( sounds.Count > 0 )
					{
						foreach ( var sound in sounds ) builder.AddSurface( sound );
						builder.AddCollisionMesh( solid, solidIndices, solidSounds );
					}
					else
					{
						builder.AddCollisionMesh( solid, solidIndices );
					}

					models.Add( builder.Create() );
				}
			}
		}
		finally
		{
			pictures?.Dispose();
		}

		return models;
	}

	/// <summary>
	/// Something the game builds from jointed parts is put together from those parts, each able to come loose.
	/// Returns false for anything made in one piece.
	/// </summary>
	bool AddParts( GameObject holder, string file )
	{
		string name = PakFile.Normalize( file );
		if ( name.StartsWith( "%level%/" ) ) return false;

		var parts = Host.StructureParts( name );
		if ( parts.Count == 0 ) return false;

		int made = 0;
		foreach ( var part in parts )
		{
			var model = Host.LoadPart( name, part );
			if ( model is null || !model.IsValid() || model.IsError ) continue;

			var piece = new GameObject( holder, true, part );
			piece.AddComponent<ModelRenderer>().Model = model;
			piece.AddComponent<ModelCollider>().Model = model;

			// Posts and frames take more than sheets and boards.
			float size = ( model.Bounds.Size * holder.LocalScale ).Length;
			bool frame = part.Contains( "pillar", StringComparison.OrdinalIgnoreCase ) || part.Contains( "pole", StringComparison.OrdinalIgnoreCase ) || part.Contains( "base", StringComparison.OrdinalIgnoreCase );
			piece.AddComponent<Items.StructurePart>().Health = Math.Clamp( size * ( frame ? 1.2f : 0.35f ), 12f, 400f );
			made++;
		}

		return made > 0;
	}

	/// <summary>
	/// The sea at the level's water height: this engine's own water to look at, and a volume under it that
	/// things float and people swim in. The level's own recording of the shore plays near it.
	/// </summary>
	void AddSea( GameObject root, TerrainFile terrain, System.Numerics.Vector3 origin )
	{
		float middle = terrain.WorldSize * 0.5f;
		float reach = terrain.WorldSize * GameMount.Scale * 1.5f;

		var sea = new GameObject( root, true, "Sea" );
		sea.LocalPosition = GameMount.ToScene( new System.Numerics.Vector3( middle, middle, terrain.WaterLevel ) - origin );

		var material = Material.Load( "materials/water/water_clear.vmat" );
		if ( material.IsValid() && !material.IsError )
		{
			var surface = sea.AddComponent<WaterBody>();
			surface.Material = material;
			surface.Size = new Vector2( reach * 2f, reach * 2f );
			surface.Depth = 2000f;
			surface.Underwater = true;

			// As open sea it is drawn in rings around the viewer; as one sheet the size of the level it costs most of the frame.
			surface.Ocean = true;

			// Its rippling light is thrown on everything inside its bounds, dry land included, so it stays off.
			surface.Effects = false;
		}
		else
		{
			var plain = BuildSea( terrain, origin );
			if ( plain is not null ) new GameObject( root, true, "Sea surface" ).AddComponent<ModelRenderer>().Model = plain;
		}

		string shore = $"sounds/l_{_level.ToLowerInvariant()}/l_{_level.ToLowerInvariant()}/ambience_ocean_with_small_wav";
		foreach ( var candidate in new[] { shore, "sounds/l_island/l_island/ambience_ocean_with_small_wav", "sounds/l_harbour/l_harbour/ambience_ocean_with_small_wav" } )
		{
			var bank = Host.FindBank( candidate[..candidate.LastIndexOf( (char)47 )] );
			if ( bank is null ) continue;
			sea.AddComponent<SeaSound>().Shore = Host.AssetPath( candidate + ".vsnd" );
			break;
		}
	}

	/// <summary>Which of this engine's surfaces a kind of ground is nearest to, going by what the level calls it.</summary>
	static string Tread( string described )
	{
		string name = described.ToLowerInvariant();
		if ( name.Contains( "sand" ) || name.Contains( "beach" ) ) return "sand";
		if ( name.Contains( "rock" ) || name.Contains( "cliff" ) || name.Contains( "stone" ) || name.Contains( "pebble" ) || name.Contains( "gravel" ) ) return "gravel";
		if ( name.Contains( "mud" ) ) return "mud";
		if ( name.Contains( "snow" ) || name.Contains( "ice" ) ) return "snow";
		if ( name.Contains( "road" ) || name.Contains( "soil" ) || name.Contains( "dirt" ) ) return "dirt";
		if ( name.Contains( "grass" ) || name.Contains( "fern" ) || name.Contains( "leaves" ) || name.Contains( "forest" ) || name.Contains( "plains" ) ) return "grass";
		return "dirt";
	}

	/// <summary>The sea: one flat sheet at the level's water height, reaching well past the terrain.</summary>
	Model BuildSea( TerrainFile terrain, System.Numerics.Vector3 origin )
	{
		float edge = terrain.WorldSize * 0.5f, middle = terrain.WorldSize * 0.5f;
		var corners = new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) };
		var vertices = new List<Vertex>();
		var bounds = new BBox();

		for ( int i = 0; i < 4; i++ )
		{
			var position = GameMount.ToScene( new System.Numerics.Vector3( middle + corners[i].Item1 * edge * 3f, middle + corners[i].Item2 * edge * 3f, terrain.WaterLevel ) - origin );
			vertices.Add( new Vertex( position, Vector3.Up, new Vector4( 1f, 0f, 0f, 1f ), new Vector2( i % 2, i / 2 ) ) );
			bounds = i == 0 ? new BBox( position, position ) : bounds.AddPoint( position );
		}

		// Clear enough near the shore to see the bottom, with the colour of shallow tropical water.
		var material = Host.CreateTintMaterial( $"levels/{_level.ToLowerInvariant()}_sea", new Color( 0.10f, 0.42f, 0.50f ), 0.72f );
		lock ( Host.CreateLock )
		{
			var builder = Model.Builder.WithName( Host.AssetPath( $"levels/{_level.ToLowerInvariant()}_sea.vmdl" ) );
			var mesh = new Mesh( material );
			mesh.CreateVertexBuffer<Vertex>( vertices.Count, vertices );
			mesh.CreateIndexBuffer( 12, new List<int> { 0, 1, 2, 1, 3, 2, 0, 2, 1, 1, 2, 3 } );
			mesh.Bounds = bounds;
			builder.AddMesh( mesh );
			return builder.Create();
		}
	}

	static System.Numerics.Vector3 Vector( string text, System.Numerics.Vector3 fallback )
	{
		var n = Numbers( text );
		return n.Length == 3 ? new System.Numerics.Vector3( n[0], n[1], n[2] ) : fallback;
	}

	static float[] Numbers( string text )
	{
		if ( string.IsNullOrWhiteSpace( text ) ) return Array.Empty<float>();

		var parts = text.Split( ',' );
		var values = new float[parts.Length];
		for ( int i = 0; i < parts.Length; i++ )
			if ( !float.TryParse( parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i] ) ) return Array.Empty<float>();
		return values;
	}
}
