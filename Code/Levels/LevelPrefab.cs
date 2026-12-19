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

		/// <summary>For a door: how far it swings, and the game's sound events for opening and closing it.</summary>
		public float DoorRange;
		public string DoorOpen, DoorClose;

		/// <summary>What the level says it weighs, in kilograms; zero when it does not say.</summary>
		public float Mass;
	}

	protected override object Load()
	{
		TerrainFile terrain = null;
		XmlNode mission = null, levelData = null;
		byte[] indoor = null;

		using ( var pak = Host.OpenLevel( _level ) )
		{
			foreach ( var entry in pak.Entries )
			{
				try
				{
					if ( entry.Name == "terrain/terrain.dat" ) terrain = new TerrainFile( entry.Read() );
					else if ( entry.Name == "terrain/indoor.dat" ) indoor = entry.Read();
					else if ( entry.Name == "leveldata.xml" ) levelData = XmlNode.Parse( entry.Read() );
					else if ( mission is null && entry.Name.StartsWith( "mission_" ) && entry.Name.EndsWith( ".xml" ) ) mission = XmlNode.Parse( entry.Read() );
				}
				catch ( Exception e )
				{
					Log.Warning( $"Crysis: couldn't read {entry.Name} of {_level}: {e.Message}" );
				}
			}
		}

		// What stands in the level's rooms, tunnels and decks is kept apart from what stands outside.
		if ( terrain is not null && indoor is not null ) terrain.ReadIndoor( indoor );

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
			var mark = root.AddComponent<LevelMark>();
			mark.Level = _level;
			mark.Origin = new Vector3( origin.X, origin.Y, origin.Z );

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
			// The haze thins with height but never ends below the level's highest ground: a hilltop rising above where it
			// stopped would stand out clear and sharp against the misted slopes below it.
			if ( terrain is not null )
			{
				float top = float.MinValue;
				foreach ( var sector in terrain.Sectors )
					if ( sector.Heights is { Length: > 0 } heights ) top = MathF.Max( top, heights.Max() );
				if ( top > float.MinValue ) haze.Height = MathF.Max( haze.Height, ( top - origin.Z ) * GameMount.Scale * 1.4f );
			}
			haze.VerticalFalloffExponent = 1f;
			// Kept low, so that what faces away from the sun stays dark and distant slopes keep their shape.
			sun.AddComponent<AmbientLight>().Color = skyShade;

			// The level's own colour filters at its time of day, as the game's colour grading applies them.
			if ( mission is not null )
			{
				var filters = root.AddComponent<LevelFilters>();
				filters.Levels = new Vector4( Amount( "Levels: min input", 0f ), Amount( "Levels: gamma", 1f ), Amount( "Levels: max input", 255f ), Amount( "Levels: minimum output", 0f ) );
				filters.MaxOutput = Amount( "Levels: max output", 255f );
				var photo = Shade( "Filters: photofilter color", Color.Black );
				filters.PhotoFilter = new Vector4( photo.r, photo.g, photo.b, Amount( "Filters: photofilter density", 0f ) );

				// Saturation towards the luminance, contrast round the middle grey, brightness as a scale.
				float saturation = Amount( "Color: saturation", 1f ), contrast = Amount( "Color: contrast", 1f ), brightness = Amount( "Color: brightness", 1f );
				var luma = new Vector3( 0.2126f, 0.7152f, 0.0722f );
				float offset = brightness * 0.5f * ( 1f - contrast );
				Vector4 Row( Vector3 unit ) { var v = ( luma * ( 1f - saturation ) + unit * saturation ) * ( brightness * contrast ); return new Vector4( v.x, v.y, v.z, offset ); }
				filters.Row0 = Row( new Vector3( 1f, 0f, 0f ) );
				filters.Row1 = Row( new Vector3( 0f, 1f, 0f ) );
				filters.Row2 = Row( new Vector3( 0f, 0f, 1f ) );

				var chosen = Shade( "Selective Color: color", Color.Black );
				filters.SelectColor = new Vector3( chosen.r, chosen.g, chosen.b );
				filters.Select = new Vector4( Amount( "Selective Color: cyans", 0f ), Amount( "Selective Color: magentas", 0f ), Amount( "Selective Color: yellows", 0f ), Amount( "Selective Color: blacks", 0f ) ) / 100f;
			}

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

				AddSea( root, terrain, origin, mission?.Child( "Environment" ), Shade( "Ocean fog color", new Color( 0.082f, 0.337f, 0.447f ) ), Amount( "Ocean fog density", 0.04f ) );
			}

			int lights = mission is null ? 0 : AddLights( root, mission, origin );
			int effects = mission is null ? 0 : AddEffects( root, mission, origin );
			int decals = mission is null ? 0 : AddDecals( root, mission, origin );
			int sounds = mission is null ? 0 : AddSounds( root, mission, origin );
			int fogs = mission is null ? 0 : AddFog( root, mission, origin );
			int clouds = mission is null ? 0 : AddClouds( root, mission, origin );
			// The level's wind, which the plants lean in while it is loaded.
			var windVector = Vector( mission?.Child( "Environment" )?.Child( "EnvState" )?.Get( "WindVector" ), new System.Numerics.Vector3( 1f, 0f, 0f ) );
			var wind = root.AddComponent<LevelWind>();
			wind.Way = GameMount.ToSceneDirection( windVector ).WithZ( 0f );
			wind.Speed = new Vector2( windVector.X, windVector.Y ).Length;
			int ropes = mission is null ? 0 : AddRopes( root, mission, origin );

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

				if ( item.DoorRange > 0f )
				{
					var door = go.AddComponent<Items.HingedDoor>();
					door.Range = item.DoorRange;
					door.OpenSound = item.DoorOpen;
					door.CloseSound = item.DoorClose;
					count++;
					continue;
				}

				PropSetup.Apply( Host, go, model, item.Model, item.Info, item.Loose, item.Mass, DamageScale );

				// The game's axes seen through the axis swap: its forward is forward here, its right is the other way from left.
				if ( item.Spin != System.Numerics.Vector3.Zero )
					go.AddComponent<Items.Spinner>().Speed = new Vector3( item.Spin.Y, -item.Spin.X, item.Spin.Z );

				count++;
			}

			int shaped = terrain is null ? 0 : AddVoxels( root, terrain, levelData, origin );
			int waves = terrain is null ? 0 : AddWaves( root, terrain, origin );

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

			Log.Info( $"Crysis: level {_level}: {sectors} ground sectors, {fixtures} fixtures, {plants} plants, {shaped} shaped grounds, {waves} waves, {lights} lights, {effects} effects, {decals} decals, {sounds} sounds, {fogs} fog volumes, {clouds} clouds, {ropes} ropes and {count} of {placed.Count} placed objects" );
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
		IndexEntities( mission );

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
			string kindOfEntity = entity.Get( "EntityClass" ) ?? "";
			// Doors, switches and ropes name their model in a field of their own.
			string model = entity.Get( "Geometry" ) ?? entity.Child( "Properties" )?.Get( "object_Model" );
			if ( string.IsNullOrEmpty( model ) && kindOfEntity is "AdvancedDoor" or "Door" or "Switch" or "Rope" )
				model = entity.Child( "Properties" )?.Get( "fileModel" );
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
			// A rope is kept as a little skeleton of its own; any other skeleton is a character, which a sandbox level leaves out.
			bool rope = kindOfEntity == "Rope" && model.EndsWith( ".chr", StringComparison.OrdinalIgnoreCase );
			if ( !rope && !model.EndsWith( ".cgf", StringComparison.OrdinalIgnoreCase ) && !model.EndsWith( ".cga", StringComparison.OrdinalIgnoreCase ) ) continue;

			// Something the level hangs on something else (a crate on a ship's deck) is placed relative to it.
			var pose = Pose( entity );
			var item = new Placed
			{
				Name = entity.Get( "Name", "Object" ),
				Model = model,
				Position = pose.Position,
				Rotation = pose.Rotation,
				Scale = pose.Scale,
				Loose = entity.Get( "EntityClass" ) is "RigidBodyEx" or "PressurizedObject" or "BasicEntity" or "DestroyableObject",
				Mass = entity.Child( "Properties" )?.Child( "Physics" )?.GetFloat( "Mass", 0f ) ?? 0f,
			};

			if ( kindOfEntity is "AdvancedDoor" or "Door" )
			{
				var props = entity.Child( "Properties" );
				item.DoorRange = props?.Child( "Limits" )?.GetFloat( "OpeningRange", 90f ) ?? 90f;
				item.DoorOpen = props?.Child( "Sound" )?.Get( "soundOpenSound" ) ?? "";
				item.DoorClose = props?.Child( "Sound" )?.Get( "soundCloseSound" ) ?? "";
				item.Loose = false;
			}

			// What a thing weighs is usually said once, for its kind, rather than each place it stands.
			if ( item.Mass <= 0f ) item.Mass = kindMass;
			if ( entity.Get( "EntityGuid" ) is { Length: > 0 } guid && turning.TryGetValue( guid, out var spin ) ) item.Spin = spin;

			// The kind of object says how it behaves; the placed object may overrule parts of that.
			var own = entity.Child( "Properties" );
			if ( kindInfo is not null || own is not null ) item.Info = PropInfo.Read( own, kindInfo );

			found.Add( item );
		}

		return found;
	}

	readonly Dictionary<string, XmlNode> _entityById = new( StringComparer.OrdinalIgnoreCase );

	void IndexEntities( XmlNode mission )
	{
		if ( _entityById.Count > 0 ) return;
		foreach ( var entity in mission.Descendants( "Entity" ) )
			if ( entity.Get( "EntityId" ) is { Length: > 0 } id ) _entityById[id] = entity;
	}

	/// <summary>
	/// Where an entity stands in the level. The level writes a child's place relative to its parent,
	/// so the parents' places are added in, nearest last.
	/// </summary>
	(System.Numerics.Vector3 Position, System.Numerics.Quaternion Rotation, System.Numerics.Vector3 Scale) Pose( XmlNode entity, int depth = 0 )
	{
		var position = Vector( entity.Get( "Pos" ), System.Numerics.Vector3.Zero );
		var scale = Vector( entity.Get( "Scale" ), System.Numerics.Vector3.One );

		// Rotations are written with the scalar part first.
		var q = Numbers( entity.Get( "Rotate" ) );
		var rotation = q.Length == 4 ? System.Numerics.Quaternion.Normalize( new System.Numerics.Quaternion( q[1], q[2], q[3], q[0] ) ) : System.Numerics.Quaternion.Identity;

		if ( depth < 16 && entity.Get( "ParentId" ) is { Length: > 0 } parentId && _entityById.TryGetValue( parentId, out var parent ) )
		{
			var outer = Pose( parent, depth + 1 );
			position = outer.Position + System.Numerics.Vector3.Transform( position * outer.Scale, outer.Rotation );
			rotation = outer.Rotation * rotation;
			scale *= outer.Scale;
		}

		return (position, rotation, scale);
	}

	/// <summary>
	/// The level's lamps: each a point of light, or a cone where the game projects it through a picture.
	/// Lamps the level only switches on from its script stay off; the colour is the game's, scaled to this engine's light.
	/// </summary>
	int AddLights( GameObject root, XmlNode mission, System.Numerics.Vector3 origin )
	{
		IndexEntities( mission );
		var lamps = new GameObject( root, true, "Lights" );
		var libraries = new Dictionary<string, XmlNode>( StringComparer.OrdinalIgnoreCase );
		int made = 0;

		foreach ( var entity in mission.Descendants( "Entity" ) )
		{
			if ( entity.Get( "EntityClass" ) != "Light" ) continue;

			var props = entity.Child( "Properties" ) ?? ArchetypeProperties( entity.Get( "Archetype" ), libraries );
			if ( props is null || props.Get( "bActive", "1" ) == "0" ) continue;

			// The shaft of light and the glow its material asks for, drawn for lamps that only pretend to light as well.
			AddLampLooks( lamps, entity, props, origin );

			var options = props.Child( "Options" );
			if ( options?.Get( "bNegativeLight" ) == "1" || options?.Get( "bFakeLight" ) == "1" ) continue;

			var colour = props.Child( "Color" );
			var rgb = Numbers( colour?.Get( "clrDiffuse" ) );
			if ( rgb.Length != 3 ) rgb = new[] { 1f, 1f, 1f };
			float strength = colour?.GetFloat( "fDiffuseMultiplier", 1f ) ?? 1f;
			if ( strength <= 0f || rgb[0] + rgb[1] + rgb[2] <= 0.01f ) continue;

			float radius = props.GetFloat( "Radius", 5f );
			var pose = Pose( entity );

			var go = new GameObject( lamps, true, entity.Get( "Name", "Light" ) );
			go.LocalPosition = GameMount.ToScene( pose.Position - origin );

			Light light;
			var projector = props.Child( "Projector" );
			if ( projector is not null && !string.IsNullOrEmpty( projector.Get( "texture_Texture" ) ) )
			{
				// A projected lamp shines along its own x axis.
				var along = GameMount.ToSceneDirection( System.Numerics.Vector3.Transform( System.Numerics.Vector3.UnitX, pose.Rotation ) );
				go.LocalRotation = Rotation.LookAt( along );
				var spot = go.AddComponent<SpotLight>();
				float half = Math.Clamp( projector.GetFloat( "fProjectorFov", 90f ) * 0.5f, 5f, 85f );
				spot.ConeOuter = half;
				spot.ConeInner = half * 0.7f;
				spot.Radius = radius * GameMount.Scale;
				light = spot;
			}
			else
			{
				var point = go.AddComponent<PointLight>();
				point.Radius = radius * GameMount.Scale;
				light = point;
			}

			light.LightColor = new Color( rgb[0], rgb[1], rgb[2] ) * Math.Clamp( strength, 0.1f, 10f );
			light.Shadows = options?.Get( "bCastShadow" ) == "1" || options?.GetInt( "nCastShadows" ) > 0;
			made++;
		}

		return made;
	}

	/// <summary>
	/// What a lamp's material draws besides its light: with the game's LightBeam shader (Light.LightBeam or
	/// LightBeam.LightBeam) the shaft of light through its projector's cone, as far as its radius, and with Light.Flare
	/// the glow round it. A shaft is drawn on a pyramid round the cone, seen from inside; a glow on a square that the
	/// shader turns to the eye.
	/// </summary>
	void AddLampLooks( GameObject lamps, XmlNode entity, XmlNode props, System.Numerics.Vector3 origin )
	{
		var node = Host.LampMaterial( entity.Get( "Material" ) );
		if ( node is null ) return;
		string shader = node.Get( "Shader", "" );
		bool shaft = shader.EndsWith( ".LightBeam", StringComparison.OrdinalIgnoreCase );
		bool glow = shader.Equals( "Light.Flare", StringComparison.OrdinalIgnoreCase );
		if ( !shaft && !glow ) return;

		var colour = props.Child( "Color" );
		var rgb = Numbers( colour?.Get( "clrDiffuse" ) );
		if ( rgb.Length != 3 ) rgb = new[] { 1f, 1f, 1f };
		float strength = colour?.GetFloat( "fDiffuseMultiplier", 1f ) ?? 1f;
		var lampColor = new Vector3( rgb[0], rgb[1], rgb[2] ) * strength;
		if ( lampColor.Length <= 0.001f ) return;
		float radius = MathF.Max( props.GetFloat( "Radius", 5f ), 0.1f );
		var pose = Pose( entity );
		var at = GameMount.ToScene( pose.Position - origin );
		var along = GameMount.ToSceneDirection( System.Numerics.Vector3.Transform( System.Numerics.Vector3.UnitX, pose.Rotation ) );
		string name = entity.Get( "Name", "Lamp" );
		string id = entity.Get( "EntityId", name );
		string key = $"levels/{_level.ToLowerInvariant()}/lamp_{id}";

		if ( shaft )
		{
			var projector = props.Child( "Projector" );
			string picture = projector?.Get( "texture_Texture" );
			if ( !string.IsNullOrEmpty( picture ) && projector.Get( "bProjectInAllDirs" ) != "1" )
			{
				float fov = Math.Clamp( projector.GetFloat( "fProjectorFov", 90f ), 1f, 160f );
				float tan = MathF.Tan( fov * 0.5f * MathF.PI / 180f );
				var go = new GameObject( lamps, true, name + " (beam)" );
				go.LocalPosition = at;
				go.LocalRotation = Rotation.LookAt( along );

				var material = Host.CreateLampBeam( key + "_beam", Host.LampPicture( picture ), ( node.GetInt( "GenMask", 0 ) & 1 ) != 0 );
				material.Set( "LightColor", lampColor );
				material.Set( "TanHalfFov", tan );
				material.Set( "NearPlane", projector.GetFloat( "fProjectorNearPlane", 0f ) * GameMount.Scale );
				material.Set( "Radius", radius * GameMount.Scale );

				// The pyramid round the cone, its faces turned inwards so the far ones are drawn, from inside or out.
				float far = radius * GameMount.Scale * 1.02f;
				float side = far * tan * 1.05f;
				var apex = Vector3.Zero;
				var corners = new[] { new Vector3( far, side, side ), new Vector3( far, -side, side ), new Vector3( far, -side, -side ), new Vector3( far, side, -side ) };
				var vertices = new List<Vertex>();
				void Face( Vector3 a, Vector3 b, Vector3 c )
				{
					// The shader reads the lamp's aim from the tangent (forward) and its up from the normal.
					foreach ( var p in new[] { a, b, c } ) vertices.Add( new Vertex( p, Vector3.Up, new Vector4( 1f, 0f, 0f, 1f ), Vector2.Zero ) );
				}
				for ( int k = 0; k < 4; k++ ) Face( apex, corners[k], corners[( k + 1 ) % 4] );
				Face( corners[0], corners[2], corners[1] );
				Face( corners[0], corners[3], corners[2] );
				var indices = Enumerable.Range( 0, vertices.Count ).ToList();
				var bounds = new BBox( new Vector3( 0f, -side, -side ), new Vector3( far, side, side ) );

				Model model;
				lock ( Host.CreateLock )
				{
					var mesh = new Mesh( material );
					mesh.CreateVertexBuffer<Vertex>( vertices.Count, vertices );
					mesh.CreateIndexBuffer( indices.Count, indices );
					mesh.Bounds = bounds;
					model = Model.Builder.WithName( Host.AssetPath( key + "_beam.vmdl" ) ).AddMesh( mesh ).Create();
				}
				var drawn = go.AddComponent<ModelRenderer>();
				drawn.Model = model;
				drawn.RenderType = ModelRenderer.ShadowRenderType.Off;
			}
		}

		if ( glow )
		{
			var style = props.Child( "Style" );
			float scale = style?.GetFloat( "fCoronaScale", 1f ) ?? 1f;
			float growth = style?.GetFloat( "fCoronaDistSizeFactor", 1f ) ?? 1f;
			if ( scale <= 0f ) return;
			var go = new GameObject( lamps, true, name + " (glow)" );
			go.LocalPosition = at;

			var material = Host.CreateLampFlare( node, key + "_glow" );
			var tint = GameMount.ColorOf( node.Get( "Diffuse", "1,1,1" ) );
			float size = 0.35f * scale * GameMount.Scale;
			material.Set( "FlareColor", new Vector3( tint.r, tint.g, tint.b ) * lampColor );
			material.Set( "Size", size );
			material.Set( "Growth", 0.008f * growth );
			material.Set( "Lift", MathF.Min( size, 0.3f * GameMount.Scale ) );

			var vertices = new List<Vertex>();
			foreach ( var uv in new[] { new Vector2( 0, 0 ), new Vector2( 1, 0 ), new Vector2( 1, 1 ), new Vector2( 0, 1 ) } )
				vertices.Add( new Vertex( new Vector3( 0f, ( uv.x * 2f - 1f ) * size, ( 1f - uv.y * 2f ) * size ), Vector3.Forward, new Vector4( 0f, 1f, 0f, 1f ), uv ) );
			var indices = new List<int> { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 };
			Model model;
			lock ( Host.CreateLock )
			{
				var mesh = new Mesh( material );
				mesh.CreateVertexBuffer<Vertex>( vertices.Count, vertices );
				mesh.CreateIndexBuffer( indices.Count, indices );
				mesh.Bounds = new BBox( -4000f, 4000f );
				model = Model.Builder.WithName( Host.AssetPath( key + "_glow.vmdl" ) ).AddMesh( mesh ).Create();
			}
			var drawn = go.AddComponent<ModelRenderer>();
			drawn.Model = model;
			drawn.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
	}

	/// <summary>
	/// The level's own particle effects, each played where it stands while someone is near. Effects the level only
	/// starts from its script stay off. The game sends an effect out along the entity's up axis.
	/// </summary>
	int AddEffects( GameObject root, XmlNode mission, System.Numerics.Vector3 origin )
	{
		IndexEntities( mission );
		var holder = new GameObject( root, true, "Effects" );
		var libraries = new Dictionary<string, XmlNode>( StringComparer.OrdinalIgnoreCase );
		int made = 0;

		foreach ( var entity in mission.Descendants( "Entity" ) )
		{
			if ( entity.Get( "EntityClass" ) != "ParticleEffect" ) continue;

			var props = entity.Child( "Properties" ) ?? ArchetypeProperties( entity.Get( "Archetype" ), libraries );
			if ( props is null || props.Get( "bActive", "1" ) == "0" ) continue;

			string name = props.Get( "ParticleEffect" );
			if ( string.IsNullOrWhiteSpace( name ) || Host.FindEffect( name ) is null ) continue;

			var pose = Pose( entity );
			// The game's emitters point along their own y axis: that is why nearly every one the levels place is turned
			// a quarter about x, to stand it up.
			var up = GameMount.ToSceneDirection( System.Numerics.Vector3.Transform( System.Numerics.Vector3.UnitY, pose.Rotation ) );

			var go = new GameObject( holder, true, entity.Get( "Name", "Effect" ) );
			go.LocalPosition = GameMount.ToScene( pose.Position - origin );
			go.LocalRotation = Rotation.LookAt( up.LengthSquared > 0.001f ? up : Vector3.Up );

			var effect = go.AddComponent<LevelEffect>();
			effect.Effect = name;
			effect.Scale = props.GetFloat( "Scale", 1f ) * MathF.Max( pose.Scale.Z, 0.01f );
			made++;
		}

		return made;
	}

	/// <summary>
	/// The decals the level lays over its ground and walls. Each is a box: its own x and y span the picture and it
	/// is projected down its z axis onto whatever lies in it. Ground decals always face straight down, turned only about
	/// the vertical.
	/// </summary>
	int AddDecals( GameObject root, XmlNode mission, System.Numerics.Vector3 origin )
	{
		var holder = new GameObject( root, true, "Decals" );
		int made = 0;

		foreach ( var item in mission.Descendants( "Object" ) )
		{
			if ( item.Get( "Type" ) != "Decal" ) continue;
			string material = item.Get( "Material" );
			if ( string.IsNullOrWhiteSpace( material ) ) continue;
			if ( !Host.FileExists( PakFile.Normalize( material ) + ".mtl" ) ) continue;

			var position = Vector( item.Get( "Pos" ), System.Numerics.Vector3.Zero );
			var scale = Vector( item.Get( "Scale" ), System.Numerics.Vector3.One );
			var q = Numbers( item.Get( "Rotate" ) );
			var rotation = q.Length == 4 ? System.Numerics.Quaternion.Normalize( new System.Numerics.Quaternion( q[1], q[2], q[3], q[0] ) ) : System.Numerics.Quaternion.Identity;

			var x = System.Numerics.Vector3.Transform( System.Numerics.Vector3.UnitX, rotation );
			var y = System.Numerics.Vector3.Transform( System.Numerics.Vector3.UnitY, rotation );
			var z = System.Numerics.Vector3.Transform( System.Numerics.Vector3.UnitZ, rotation );
			if ( item.Get( "ProjectionType" ) == "2" )
			{
				y = System.Numerics.Vector3.Normalize( new System.Numerics.Vector3( y.X, y.Y, 0f ) is { } flat && flat.LengthSquared() > 0.0001f ? flat : System.Numerics.Vector3.UnitY );
				z = System.Numerics.Vector3.UnitZ;
			}

			var go = new GameObject( holder, true, item.Get( "Name", "Decal" ) );
			go.LocalPosition = GameMount.ToScene( position - origin );
			go.LocalRotation = Rotation.LookAt( -GameMount.ToSceneDirection( z ), GameMount.ToSceneDirection( y ) );

			var decal = go.AddComponent<LevelDecal>();
			decal.Material = material;
			decal.Size = new Vector2( 2f * MathF.Abs( scale.X ), 2f * MathF.Abs( scale.Y ) ) * GameMount.Scale;
			float reach = MathF.Max( 2f * MathF.Abs( scale.Z ), 0.5f ) * MathF.Max( item.GetFloat( "ProjectionDepth", 1f ), 0.25f );
			decal.Depth = Math.Clamp( reach * GameMount.Scale, 12f, 2000f );
			decal.Layer = item.GetInt( "SortPriority", 0 );
			made++;
		}

		return made;
	}

	/// <summary>
	/// The level's own sounds: ambience heard all over the areas linked to it, sounds at fixed spots, and sounds
	/// that come now and then. Each is found among the game's recordings by its event's name.
	/// Spots the level only starts from its script stay silent.
	/// </summary>
	int AddSounds( GameObject root, XmlNode mission, System.Numerics.Vector3 origin )
	{
		IndexEntities( mission );
		var holder = new GameObject( root, true, "Sounds" );
		int made = 0;

		// Which areas each sound is heard in: an area names what it holds.
		var areas = new Dictionary<string, List<XmlNode>>( StringComparer.OrdinalIgnoreCase );
		foreach ( var shape in mission.Descendants( "Entity" ) )
		{
			if ( shape.Get( "EntityClass" ) != "AreaShape" ) continue;
			var area = shape.Child( "Area" );
			foreach ( var held in area?.Child( "Entities" )?.ChildrenNamed( "Entity" ) ?? Enumerable.Empty<XmlNode>() )
				if ( held.Get( "Id" ) is { Length: > 0 } id )
				{
					if ( !areas.TryGetValue( id, out var list ) ) areas[id] = list = new List<XmlNode>();
					list.Add( shape );
				}
		}

		foreach ( var entity in mission.Descendants( "Entity" ) )
		{
			string kind = entity.Get( "EntityClass" );
			if ( kind is not ( "AmbientVolume" or "SoundEventSpot" or "RandomSoundVolume" ) ) continue;

			var props = entity.Child( "Properties" );
			if ( props is null || props.Get( "bEnabled", "1" ) == "0" ) continue;
			if ( kind == "SoundEventSpot" && props.Get( "bPlay", "0" ) != "1" ) continue;

			string file = Host.EventSample( props.Get( "soundName" ) );
			if ( file is null ) continue;
			var files = Host.EventSamples( props.Get( "soundName" ) ) ?? new[] { file };

			var pose = Pose( entity );
			string id = entity.Get( "EntityId", "" );
			var shapes = areas.TryGetValue( id, out var linked ) ? linked : null;

			if ( kind == "AmbientVolume" )
			{
				if ( shapes is null ) continue;
				foreach ( var shape in shapes )
				{
					var shapePose = Pose( shape );
					var go = new GameObject( holder, true, entity.Get( "Name", "Ambience" ) );
					go.LocalPosition = GameMount.ToScene( shapePose.Position - origin );

					var sound = go.AddComponent<LevelSound>();
					sound.Kind = LevelSound.SoundKind.Ambience;
					sound.File = file;
					sound.Files = files.ToList();
					sound.Fade = MathF.Max( props.GetFloat( "OuterRadius", 10f ), 2f ) * GameMount.Scale;
					sound.Volume = 0.5f;
					foreach ( var point in shape.Child( "Area" )?.Child( "Points" )?.ChildrenNamed( "Point" ) ?? Enumerable.Empty<XmlNode>() )
					{
						var at = System.Numerics.Vector3.Transform( Vector( point.Get( "Pos" ), System.Numerics.Vector3.Zero ) * shapePose.Scale, shapePose.Rotation );
						var flat = GameMount.ToScene( at );
						sound.Outline.Add( new Vector3( flat.x, flat.y, 0f ) );
					}
					made++;
				}
				continue;
			}

			var spot = new GameObject( holder, true, entity.Get( "Name", "Sound" ) );
			spot.LocalPosition = GameMount.ToScene( pose.Position - origin );
			var played = spot.AddComponent<LevelSound>();
			played.File = file;
			played.Files = files.ToList();
			if ( kind == "RandomSoundVolume" )
			{
				played.Kind = LevelSound.SoundKind.Random;
				played.MinWait = MathF.Max( props.GetFloat( "MinWaitTime", 5f ), 0.5f );
				played.MaxWait = MathF.Max( props.GetFloat( "MaxWaitTime", 15f ), played.MinWait );
				played.Fade = MathF.Max( props.GetFloat( "DiscRadius", 10f ), 5f ) * 4f * GameMount.Scale;
				played.Volume = 0.7f;
			}
			else
			{
				played.Kind = LevelSound.SoundKind.Spot;
				played.Fade = 40f * GameMount.Scale;
			}
			made++;
		}

		return made;
	}

	/// <summary>
	/// The level's banks of fog: a box (or a ball, drawn here as its box) of the game's colour and thickness,
	/// its size given from the middle out.
	/// </summary>
	int AddFog( GameObject root, XmlNode mission, System.Numerics.Vector3 origin )
	{
		IndexEntities( mission );
		var holder = new GameObject( root, true, "Fog" );
		int made = 0;

		foreach ( var entity in mission.Descendants( "Entity" ) )
		{
			if ( entity.Get( "EntityClass" ) != "FogVolume" ) continue;
			var props = entity.Child( "Properties" );
			if ( props is null || props.Get( "bActive", "1" ) == "0" ) continue;

			var size = props.Child( "Size" );
			var half = new System.Numerics.Vector3( size?.GetFloat( "x", 1f ) ?? 1f, size?.GetFloat( "y", 1f ) ?? 1f, size?.GetFloat( "z", 1f ) ?? 1f );
			var pose = Pose( entity );
			half *= pose.Scale;

			var go = new GameObject( holder, true, entity.Get( "Name", "Fog" ) );
			go.LocalPosition = GameMount.ToScene( pose.Position - origin );
			go.LocalRotation = GameMount.ToSceneRotation( pose.Rotation );

			var extent = new Vector3( half.Y, half.X, half.Z ) * GameMount.Scale;
			var rgb = Numbers( props.Get( "color_Color" ) );
			var fog = go.AddComponent<VolumetricFogVolume>();
			fog.Bounds = new BBox( -extent, extent );
			fog.Color = rgb.Length == 3 ? new Color( rgb[0], rgb[1], rgb[2] ) : Color.White;
			fog.Strength = Math.Clamp( props.GetFloat( "GlobalDensity", 0.1f ) * 4f, 0.02f, 2f );
			made++;
		}

		return made;
	}

	/// <summary>The level's clouds, each built from its cloud file and drifting as the level says.</summary>
	int AddClouds( GameObject root, XmlNode mission, System.Numerics.Vector3 origin )
	{
		IndexEntities( mission );
		var holder = new GameObject( root, true, "Clouds" );
		int made = 0;

		foreach ( var entity in mission.Descendants( "Entity" ) )
		{
			if ( entity.Get( "EntityClass" ) != "Cloud" ) continue;
			var props = entity.Child( "Properties" );
			string file = props?.Get( "file_CloudFile" );
			if ( string.IsNullOrWhiteSpace( file ) || !Host.FileExists( PakFile.Normalize( file ) ) ) continue;

			var pose = Pose( entity );
			var go = new GameObject( holder, true, entity.Get( "Name", "Cloud" ) );
			go.LocalPosition = GameMount.ToScene( pose.Position - origin );

			var cloud = go.AddComponent<LevelCloud>();
			cloud.CloudFile = file;
			cloud.Material = entity.Get( "Material", "" );
			cloud.Scale = MathF.Max( pose.Scale.Z, 0.01f ) * MathF.Max( props.GetFloat( "fScale", 1f ), 0.01f ) * GameMount.Scale;

			var movement = props.Child( "Movement" );
			if ( movement?.Get( "bAutoMove" ) == "1" )
			{
				cloud.Drift = GameMount.ToSceneDirection( Vector( movement.Get( "vector_Speed" ), System.Numerics.Vector3.Zero ) ) * GameMount.Scale;
				var box = Vector( movement.Get( "vector_SpaceLoopBox" ), System.Numerics.Vector3.Zero );
				cloud.LoopBox = new Vector3( box.Y, box.X, box.Z ) * 0.5f * GameMount.Scale;
			}
			made++;
		}

		// Far-off clouds: one sheet each, in the level's cloud picture, turned always toward the viewer.
		foreach ( var item in mission.Descendants( "Object" ) )
		{
			if ( item.Get( "Type" ) != "DistanceCloud" ) continue;
			if ( Host.MaterialPicture( item.Get( "Material", "" ) ) is not { } look ) continue;
			var picture = Host.LoadTiles( look.Picture, 1, 1 );
			if ( picture is not { Length: > 0 } || picture[0] is null ) continue;

			var at = Vector( item.Get( "Pos" ), System.Numerics.Vector3.Zero );
			var size = Vector( item.Get( "Scale" ), System.Numerics.Vector3.One );
			var go = new GameObject( holder, true, item.Get( "Name", "Far cloud" ) );
			go.LocalPosition = GameMount.ToScene( at - origin );

			var drawn = go.AddComponent<SpriteRenderer>();
			drawn.Sprite = Sprite.FromTexture( picture[0] );
			drawn.Size = new Vector2( MathF.Max( size.X, size.Y ), size.Z ) * 2f * GameMount.Scale;
			drawn.Billboard = SpriteRenderer.BillboardMode.Always;
			drawn.Color = look.Tint.WithAlpha( 1f );
			drawn.Lighting = false;
			drawn.Shadows = false;
			drawn.IsSorted = true;
			drawn.FogStrength = 0.4f;
			made++;
		}

		return made;
	}

	/// <summary>The ropes and cables the level strings between points, each hanging as heavy as the level makes it.</summary>
	int AddRopes( GameObject root, XmlNode mission, System.Numerics.Vector3 origin )
	{
		IndexEntities( mission );
		var holder = new GameObject( root, true, "Ropes" );
		int made = 0;

		foreach ( var entity in mission.Descendants( "Entity" ) )
		{
			if ( entity.Get( "EntityClass" ) != "RopeEntity" ) continue;
			var rope = entity.Child( "Rope" );
			var points = rope?.Child( "Points" )?.ChildrenNamed( "Point" ).Select( x => Vector( x.Get( "Pos" ), System.Numerics.Vector3.Zero ) ).ToList();
			if ( points is null || points.Count < 2 ) continue;

			var pose = Pose( entity );
			var go = new GameObject( holder, true, entity.Get( "Name", "Rope" ) );
			go.LocalPosition = GameMount.ToScene( pose.Position - origin );

			var hung = go.AddComponent<LevelRope>();
			foreach ( var point in points )
				hung.Points.Add( GameMount.ToSceneDirection( System.Numerics.Vector3.Transform( point * pose.Scale, pose.Rotation ) ) * GameMount.Scale );
			hung.Radius = Math.Clamp( rope.GetFloat( "radius", 0.02f ), 0.005f, 0.5f ) * GameMount.Scale;
			hung.Sides = rope.GetInt( "num_sides", 4 );
			hung.Pieces = Math.Clamp( rope.GetInt( "num_seg", 16 ), 2, 48 );
			hung.Material = entity.Get( "Material", "" );
			hung.Loose = rope.GetFloat( "mass", 0f ) > 0f;
			made++;
		}

		return made;
	}

	XmlNode ArchetypeProperties( string archetype, Dictionary<string, XmlNode> libraries )
	{
		int dot = archetype?.IndexOf( '.' ) ?? -1;
		if ( dot <= 0 ) return null;
		string library = archetype[..dot].ToLowerInvariant();
		if ( !libraries.TryGetValue( library, out var root ) )
		{
			try
			{
				var data = Host.ReadFile( $"libs/entityarchetypes/{library}.xml" );
				root = data is null ? null : XmlNode.Parse( data );
			}
			catch ( Exception ) { root = null; }
			libraries[library] = root;
		}

		string name = archetype[( dot + 1 )..];
		return root?.Descendants( "EntityPrototype" ).FirstOrDefault( x => string.Equals( x.Get( "Name" ), name, StringComparison.OrdinalIgnoreCase ) )?.Child( "Properties" );
	}

	/// <summary>Weights the game gives its kinds of object, by the full name of the kind.</summary>
	readonly Dictionary<string, float> _kindMasses = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, PropInfo> _kindInfo = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The game counts damage and health on a larger scale than weapons deal here; both are brought down alike.</summary>
	internal const float DamageScale = 0.35f;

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
	/// <summary>
	/// The level's freely shaped ground (overhangs, cave mouths, cliffs) from the finished surfaces the game keeps for
	/// it. The surfaces carry no picture coordinates: the game lays its ground pictures on from the three sides, so each
	/// face here takes them from the side it most faces, at the size the level gives the kind of ground.
	/// </summary>
	int AddVoxels( GameObject root, TerrainFile terrain, XmlNode levelData, System.Numerics.Vector3 origin )
	{
		if ( terrain.Voxels.Count == 0 ) return 0;

		var kinds = new Dictionary<string, (string Material, float Scale)>( StringComparer.OrdinalIgnoreCase );
		foreach ( var type in levelData?.Child( "SurfaceTypes" )?.ChildrenNamed( "SurfaceType" ) ?? Enumerable.Empty<XmlNode>() )
			if ( type.Get( "Name" ) is { Length: > 0 } kindName )
				kinds[kindName] = (type.Get( "DetailMaterial" ) ?? "", MathF.Max( type.GetFloat( "DetailScaleX", 1f ), 0.1f ));

		var materials = new Dictionary<string, (Material Look, float Period)>( StringComparer.OrdinalIgnoreCase );
		(Material Look, float Period) Look( string surface )
		{
			surface ??= "";
			if ( materials.TryGetValue( surface, out var known ) ) return known;

			Material look = null;
			float period = 2.5f;
			if ( kinds.TryGetValue( surface, out var kind ) && kind.Material.Length > 0 && Host.LoadSurfaceTextures( kind.Material, out var own, out var relief ) )
			{
				look = Host.CreateGroundMaterial( $"levels/{_level.ToLowerInvariant()}_shaped_{surface}", own, relief, Texture.White );
				period = 2.5f / kind.Scale;
			}
			look ??= Host.CreateColorMaterial( $"levels/{_level.ToLowerInvariant()}_shaped_{surface}", Texture.Create( 1, 1 ).WithData( new byte[] { 110, 104, 96, 255 } ).Finish() );
			return materials[surface] = (look, period);
		}

		var holder = new GameObject( root, true, "Shaped ground" );
		int made = 0;
		for ( int index = 0; index < terrain.Voxels.Count; index++ )
		{
			var voxel = terrain.Voxels[index];
			CgfFile cgf;
			try { cgf = new CgfFile( voxel.Model ); }
			catch ( Exception ) { continue; }

			string first = voxel.Surfaces.FirstOrDefault( x => !string.IsNullOrEmpty( x ) );
			var layers = new Dictionary<string, (List<Vertex> Vertices, List<int> Indices)>( StringComparer.OrdinalIgnoreCase );
			var solid = new List<Vector3>();
			var solidIndices = new List<int>();
			var bounds = new BBox();
			bool any = false;

			foreach ( var part in cgf.Parts )
			{
				if ( part.Positions is null || part.Indices is null ) continue;
				// The part's own node is already applied to its positions; only the placement in the level is left.
				var place = voxel.Placement;
				var turn = place with { M41 = 0f, M42 = 0f, M43 = 0f };

				foreach ( var subset in part.Subsets.Count > 0 ? part.Subsets : new List<CgfFile.Subset> { new() { FirstIndex = 0, IndexCount = part.Indices.Length } } )
				{
					string surface = subset.MaterialId >= 0 && subset.MaterialId < voxel.Surfaces.Length && !string.IsNullOrEmpty( voxel.Surfaces[subset.MaterialId] )
						? voxel.Surfaces[subset.MaterialId] : first;
					var look = Look( surface );
					if ( !layers.TryGetValue( surface ?? "", out var layer ) ) layers[surface ?? ""] = layer = (new List<Vertex>(), new List<int>());

					for ( int t = subset.FirstIndex; t + 2 < subset.FirstIndex + subset.IndexCount && t + 2 < part.Indices.Length; t += 3 )
					{
						int ia = part.Indices[t], ib = part.Indices[t + 1], ic = part.Indices[t + 2];
						var a = System.Numerics.Vector3.Transform( part.Positions[ia], place );
						var b = System.Numerics.Vector3.Transform( part.Positions[ib], place );
						var c = System.Numerics.Vector3.Transform( part.Positions[ic], place );
						var face = System.Numerics.Vector3.Cross( b - a, c - a );
						if ( face.LengthSquared() < 1e-12f ) continue;
						face = System.Numerics.Vector3.Normalize( face );

						// The side the face most looks towards gives its picture's two directions.
						var ax = MathF.Abs( face.X ); var ay = MathF.Abs( face.Y ); var az = MathF.Abs( face.Z );
						var across = az >= ax && az >= ay ? System.Numerics.Vector3.UnitX : ax >= ay ? System.Numerics.Vector3.UnitY : System.Numerics.Vector3.UnitX;
						var corners = new[] { (a, ia), (b, ib), (c, ic) };
						foreach ( var (corner, source) in corners )
						{
							Vector2 uv = az >= ax && az >= ay ? new Vector2( corner.X, corner.Y )
								: ax >= ay ? new Vector2( corner.Y, corner.Z ) : new Vector2( corner.X, corner.Z );
							uv /= look.Period;

							// The file's own normals shade it smoothly; the face's stands in where it has none.
							var normal = face;
							if ( part.Normals is { } normals && source < normals.Length && normals[source].LengthSquared() > 0.01f )
								normal = System.Numerics.Vector3.Normalize( System.Numerics.Vector3.TransformNormal( normals[source], turn ) );

							var position = GameMount.ToScene( corner - origin );
							var vertex = new Vertex( position, GameMount.ToSceneDirection( normal ), new Vector4( GameMount.ToSceneDirection( across ), -1f ), uv );
							vertex.TexCoord1 = new Vector4( 0.5f, 0.5f, 0f, 0f );
							layer.Indices.Add( layer.Vertices.Count );
							layer.Vertices.Add( vertex );

							solidIndices.Add( solid.Count );
							solid.Add( position );
							if ( !any ) { bounds = new BBox( position, position ); any = true; }
							else bounds = bounds.AddPoint( position );
						}
					}
				}
			}

			if ( !any ) continue;

			Model model;
			lock ( Host.CreateLock )
			{
				var builder = Model.Builder.WithName( Host.AssetPath( $"levels/{_level.ToLowerInvariant()}_shaped_{index}.vmdl" ) );
				foreach ( var (surface, layer) in layers )
				{
					if ( layer.Indices.Count == 0 ) continue;
					var mesh = new Mesh( Look( surface ).Look );
					mesh.CreateVertexBuffer<Vertex>( layer.Vertices.Count, layer.Vertices );
					mesh.CreateIndexBuffer( layer.Indices.Count, layer.Indices );
					mesh.Bounds = bounds;
					builder.AddMesh( mesh );
				}
				builder.AddCollisionMesh( solid, solidIndices );
				model = builder.Create();
			}

			var go = new GameObject( holder, true, "Shaped ground" );
			go.AddComponent<ModelRenderer>().Model = model;
			go.AddComponent<ModelCollider>().Model = model;
			made++;
		}

		return made;
	}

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

					// Each square of samples is the kind of ground most of its corners are, as the level paints it, and a
					// square whose first corner is marked as a hole is left out. A sector holds several kinds, each drawn
					// by its own layer, so the edges between them follow the painting rather than the sectors.
					var cells = new int[( n - 1 ) * ( n - 1 )];
					var used = new List<int>();
					var tally = new int[16];
					for ( int ix = 0; ix < n - 1; ix++ )
					{
						for ( int iy = 0; iy < n - 1; iy++ )
						{
							int a = ix * n + iy;
							int cell = ix * ( n - 1 ) + iy;
							if ( sector.Kinds is null ) { cells[cell] = sector.Surface; }
							else if ( sector.Kinds[a] == TerrainFile.Hole ) { cells[cell] = -2; continue; }
							else
							{
								Array.Clear( tally );
								int best = sector.Kinds[a];
								for ( int k = 0; k < 4; k++ )
								{
									int kind = sector.Kinds[a + ( k & 1 ) * n + ( k >> 1 )];
									if ( kind == TerrainFile.Hole ) continue;
									if ( ++tally[kind] > tally[best] ) best = kind;
								}
								cells[cell] = best;
							}
							if ( !used.Contains( cells[cell] ) ) used.Add( cells[cell] );
						}
					}

					var firsts = new Dictionary<int, int>();
					foreach ( int surface in used )
					{
						if ( !layers.TryGetValue( surface, out var layer ) )
							layers[surface] = layer = (new List<Vertex>(), new List<int>());
						firsts[surface] = layer.Vertices.Count;

						// Where the kind of ground has a picture and a relief of its own, those are laid over it every couple
						// of metres and the colour picture of the whole square only tints them.
						if ( !looks.TryGetValue( surface, out var look ) )
						{
							look = (null, null, 2.5f);
							if ( cover is not null && grains.TryGetValue( surface, out var described ) && described.Material.Length > 0
								&& Host.LoadSurfaceTextures( described.Material, out var own, out var relief ) )
								look = (own, relief, 2.5f / described.Scale);
							looks[surface] = look;
						}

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
							}
						}
					}

					int firstSolid = solid.Count;
					for ( int ix = 0; ix < n; ix++ )
					{
						for ( int iy = 0; iy < n; iy++ )
						{
							var position = GameMount.ToScene( new System.Numerics.Vector3( sector.X + ix * step, sector.Y + iy * step, sector.Heights[ix * n + iy] ) - origin );
							solid.Add( position );
							if ( !any ) { bounds = new BBox( position, position ); any = true; }
							else bounds = bounds.AddPoint( position );
						}
					}

					for ( int ix = 0; ix < n - 1; ix++ )
					{
						for ( int iy = 0; iy < n - 1; iy++ )
						{
							int surface = cells[ix * ( n - 1 ) + iy];
							if ( surface == -2 ) continue;
							var layer = layers[surface];
							int first = firsts[surface];
							byte tread = Sound( surface );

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
			// While it stands it is stood against as its own triangles, so a wall's doorway or window stays open; a single
			// solid shape around it would fill them. It takes that solid shape when it comes loose and falls.
			var standing = Host.LoadHollowPart( name, part );
			piece.AddComponent<ModelCollider>().Model = standing.IsValid() && !standing.IsError ? standing : model;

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
	void AddSea( GameObject root, TerrainFile terrain, System.Numerics.Vector3 origin, XmlNode environment, Color oceanFog, float oceanDensity )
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
			// The level's own sea colour is put on when the level starts: the engine's water shader is made there.
			var tint = sea.AddComponent<SeaTint>();
			var shade = SeaShade( oceanFog );
			tint.Colour = new Vector3( shade.r, shade.g, shade.b );
			tint.Clear = Math.Clamp( 0.6f / MathF.Max( oceanDensity, 0.001f ), 3f, 40f ) * GameMount.Scale;

			// Below the surface the view closes in to the level's ocean fog: its colour, and as thick as its density
			// (per metre) says.
			surface.OverrideUnderwaterFogColor = true;
			// Lit from above in the shallows, the water round a diver is lighter than the sea seen from the shore.
			surface.UnderwaterFogColor = SeaShade( oceanFog, 0.3f );
			surface.UnderwaterFogAttenuationDistance = Math.Clamp( 1f / MathF.Max( oceanDensity, 0.001f ), 4f, 60f ) * GameMount.Scale;
			surface.Size = new Vector2( reach * 2f, reach * 2f );
			surface.Depth = 2000f;
			surface.Underwater = true;

			// As open sea it is drawn in rings around the viewer; as one sheet the size of the level it costs most of the frame.
			surface.Ocean = true;

			// Its rippling light is thrown on everything inside its bounds, dry land included, so it stays off.
			surface.Effects = false;

			// The sea moves as the level's ocean animation says: the wind's heading (radians, about the game's up axis),
			// how high the waves stand (metres), how many there are and how fast they run.
			var moving = environment?.Child( "OceanAnimation" );
			if ( moving is not null )
			{
				float heading = moving.GetFloat( "WindDirection", 1f );
				float size = Math.Clamp( moving.GetFloat( "WavesSize", 0.75f ), 0f, 6f );
				float amount = Math.Clamp( moving.GetFloat( "WavesAmount", 1.5f ), 0.05f, 5f );
				float pace = Math.Clamp( moving.GetFloat( "WavesSpeed", 1f ), 0f, 10f );
				var toward = GameMount.ToSceneDirection( new System.Numerics.Vector3( MathF.Cos( heading ), MathF.Sin( heading ), 0f ) );
				surface.Waves = size > 0.001f;
				surface.WaveDirection = MathF.Atan2( toward.y, toward.x ) * 180f / MathF.PI;
				surface.WaveHeight = Math.Clamp( size * 1.5f, 0.05f, 4f ) * GameMount.Scale;
				surface.WaveLength = Math.Clamp( 40f / amount, 4f, 200f ) * GameMount.Scale;
				surface.WaveSpeed = Math.Clamp( MathF.Sqrt( pace ), 0.05f, 3f );
				surface.WaveSteepness = Math.Clamp( 0.2f + amount * 0.1f, 0f, 0.7f );
			}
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

	/// <summary>
	/// The level's ocean fog colour at the brightness this engine's water is made for: the game's colour is scaled by a
	/// multiplier for its own lighting, so only its hue is taken, at the stock water's lightness.
	/// </summary>
	static Color SeaShade( Color fog, float lightness = 0.15f )
	{
		float light = 0.2126f * fog.r + 0.7152f * fog.g + 0.0722f * fog.b;
		if ( light < 0.001f ) return new Color( 0.01f, 0.171f, 0.262f );
		float k = lightness / light;
		return new Color( Math.Clamp( fog.r * k, 0f, 1f ), Math.Clamp( fog.g * k, 0f, 1f ), Math.Clamp( fog.b * k, 0f, 1f ) );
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

	/// <summary>
	/// The waves the level rolls in to its shores: each strip made into a crest that rolls shoreward,
	/// which way being toward the higher ground on either side of it.
	/// </summary>
	int AddWaves( GameObject root, TerrainFile terrain, System.Numerics.Vector3 origin )
	{
		if ( terrain.Waves.Count == 0 ) return 0;
		var holder = new GameObject( root, true, "Waves" );
		// The game's own wave picture: white water whose alpha thins out toward the edges of the strip.
		// The game's own wave picture: white water whose alpha thins out toward the edges of the strip. Drawn with the
		// mount's shore wave shader, which also fades the strip out toward its ends and sides by the vertices' alpha, so
		// that no crest ends in a cut edge.
		Material material;
		var picture = Host.LoadTiles( "textures/defaults/water_wave.dds", 1, 1 ) is { Length: > 0 } tiles ? tiles[0] : null;
		lock ( Host.CreateLock )
		{
			material = Material.Create( Host.AssetPath( $"materials/levels/{_level.ToLowerInvariant()}_wave" ), "shaders/crytek/shore_wave.shader" );
			if ( material is null || !material.IsValid() || material.Shader?.ResourcePath?.Contains( "error" ) != false ) material = null;
			else
			{
				material.SetFeature( "Glow", 1 );
				material.Set( "Glow", true );
				material.Set( "Color", picture ?? Texture.White );
				material.Set( "TintColor", new Vector3( 0.92f, 0.96f, 1f ) );
			}
		}
		if ( material is null )
		{
			material = Host.CreateTintMaterial( $"levels/{_level.ToLowerInvariant()}_wave", new Color( 0.92f, 0.96f, 1f ), 1f );
			if ( picture is not null ) lock ( Host.CreateLock ) material.Set( "Color", picture );
		}
		const int rows = 6;
		int made = 0;

		foreach ( var wave in terrain.Waves )
		{
			var corners = wave.Corners;
			var middle = System.Numerics.Vector3.Zero;
			foreach ( var c in corners ) middle += c;
			middle /= corners.Length;

			// Across the strip, from its first corner to its second; the shore lies on the higher side.
			var across = corners[1] - corners[0];
			across.Z = 0f;
			if ( across.LengthSquared() < 0.0001f ) continue;
			across = System.Numerics.Vector3.Normalize( across );
			float ahead = terrain.HeightAt( middle.X + across.X * 30f, middle.Y + across.Y * 30f ) ?? terrain.WaterLevel;
			float behind = terrain.HeightAt( middle.X - across.X * 30f, middle.Y - across.Y * 30f ) ?? terrain.WaterLevel;
			var shore = ahead >= behind ? across : -across;

			var vertices = new System.Collections.Generic.List<Vertex>();
			var indices = new System.Collections.Generic.List<int>();
			var bounds = new BBox();
			bool first = true;
			int pieces = corners.Length / 4;
			for ( int q = 0; q + 3 < corners.Length; q += 4 )
			{
				var a0 = corners[q]; var a1 = corners[q + 1]; var b0 = corners[q + 2]; var b1 = corners[q + 3];
				int piece = q / 4;
				int start = vertices.Count;
				for ( int r = 0; r <= rows; r++ )
				{
					float t = r / (float)rows;
					// A crest: highest a third of the way in from the sea side, falling off both ways.
					float lift = MathF.Pow( MathF.Sin( t * MathF.PI ), 2f ) * 1.0f;
					foreach ( var (from, to, u) in new[] { (a0, a1, 0f), (b0, b1, 1f) } )
					{
						var point = System.Numerics.Vector3.Lerp( from, to, t ) - middle;
						point.Z = lift;
						var at = GameMount.ToSceneDirection( point ) * GameMount.Scale;
						// Faded toward both ends of the whole strip (over a fifth of its length) and toward its sea and
						// shore sides, smoothly, so the crest melts into the water.
						float along = ( piece + u ) / MathF.Max( pieces, 1 );
						float ends = MathF.Min( along, 1f - along ) / 0.2f;
						float sides = MathF.Min( t, 1f - t ) / 0.25f;
						float fade = Smooth( ends ) * Smooth( sides );
						vertices.Add( new Vertex( at, Vector3.Up, new Vector4( 1f, 0f, 0f, 1f ), new Vector2( u, t ) ) { Color = new Color( 1f, 1f, 1f, fade ) } );
						bounds = first ? new BBox( at, at ) : bounds.AddPoint( at );
						first = false;
					}
				}
				for ( int r = 0; r < rows; r++ )
				{
					int i = start + r * 2;
					indices.AddRange( new[] { i, i + 1, i + 2, i + 1, i + 3, i + 2, i, i + 2, i + 1, i + 1, i + 2, i + 3 } );
				}
			}
			if ( indices.Count == 0 ) continue;

			Model model;
			lock ( Host.CreateLock )
			{
				var mesh = new Mesh( material );
				mesh.CreateVertexBuffer<Vertex>( vertices.Count, vertices );
				mesh.CreateIndexBuffer( indices.Count, indices );
				mesh.Bounds = bounds.Grow( 200f );
				model = Model.Builder.WithName( Host.AssetPath( $"levels/{_level.ToLowerInvariant()}_wave_{made}.vmdl" ) ).AddMesh( mesh ).Create();
			}

			var go = new GameObject( holder, true, "Wave" );
			go.LocalPosition = GameMount.ToScene( new System.Numerics.Vector3( middle.X, middle.Y, MathF.Max( middle.Z, terrain.WaterLevel ) + 0.05f ) - origin );
			var drawn = go.AddComponent<ModelRenderer>();
			drawn.Model = model;
			drawn.RenderType = ModelRenderer.ShadowRenderType.Off;

			var rolling = go.AddComponent<LevelWave>();
			rolling.Shoreward = GameMount.ToSceneDirection( shore );
			rolling.Speed = wave.Speed * GameMount.Scale;
			rolling.SpeedSpread = wave.SpeedSpread * GameMount.Scale;
			rolling.Life = wave.Life;
			rolling.LifeSpread = wave.LifeSpread;
			rolling.Wander = wave.Wander * GameMount.Scale;
			rolling.Height = wave.Height;
			rolling.HeightSpread = wave.HeightSpread;
			made++;
		}

		return made;
	}

	/// <summary>0 at 0, 1 from 1 on, easing in between.</summary>
	static float Smooth( float x )
	{
		x = Math.Clamp( x, 0f, 1f );
		return x * x * ( 3f - 2f * x );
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
