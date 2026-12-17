using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;
using Sandbox.Mounting;
using Sandbox.Npcs;
using Sandbox.Npcs.Layers;

namespace CrysisMount.Characters;

/// <summary>
/// Someone or something of the installed game to put in the world: a soldier as one of the game's own
/// archetypes describes it - its look, side, toughness, eyesight and weapon - or one of its animals.
/// </summary>
public sealed class NpcPrefab : ResourceLoader<GameMount>
{
	public enum Kinds { Soldier, Bystander, Animal, Shark }

	public sealed class Entry
	{
		public Kinds Kind;
		public string Title, Group, Faction, Cdf, Weapon;
		public List<string> Variants = new();
		public float Health = 100f, Sight = 70f, FieldOfView = 160f;
		public float Walk = 60f, Run = 170f, FleeRange = 250f, Wander = 350f;
	}

	readonly Entry _entry;

	NpcPrefab( Entry entry ) => _entry = entry;

	/// <summary>The archetype libraries whose people still have their bodies in the installed game.</summary>
	static readonly (string File, string Group, string Label)[] Libraries =
	{
		("asian_new", "kpa", "KPA"),
		("chinese", "kpa", "KPA"),
		("us", "us", "US"),
		("squad_mates", "squad", "Squad"),
	};

	static readonly (string Cdf, Kinds Kind, float Walk, float Run, float Flee, float Health)[] Animals =
	{
		("objects/characters/animals/birds/chicken/chicken.cdf", Kinds.Animal, 28f, 110f, 220f, 10f),
		("objects/characters/animals/birds/plover/plover.cdf", Kinds.Animal, 30f, 120f, 300f, 8f),
		("objects/characters/animals/crab/crab.cdf", Kinds.Animal, 14f, 45f, 120f, 8f),
		("objects/characters/animals/frog/frog.cdf", Kinds.Animal, 12f, 40f, 120f, 5f),
		("objects/characters/animals/turtle/turtle.cdf", Kinds.Animal, 6f, 12f, 100f, 60f),
		("objects/characters/animals/whiteshark/greatwhiteshark.cdf", Kinds.Shark, 140f, 420f, 0f, 400f),
	};

	public static int AddAll( GameMount mount, MountContext context )
	{
		var entries = new List<(string Path, Entry Entry)>();

		try
		{
			// What each kit hands its wearer first.
			var primaries = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
			foreach ( var file in mount.FilesIn( "libs/equipmentpacks", ".xml" ) )
			{
				var read = XmlNode.Parse( mount.ReadFile( file ) );
				var pack = read?.Name == "EquipPack" ? read : read?.Descendants( "EquipPack" ).FirstOrDefault();
				if ( pack?.Get( "name" ) is { } name && pack.Get( "primary" ) is { Length: > 0 } primary ) primaries[name] = primary;
			}

			var taken = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			foreach ( var (library, group, label) in Libraries )
			{
				var root = XmlNode.Parse( mount.ReadFile( $"libs/entityarchetypes/{library}.xml" ) );
				if ( root is null ) continue;

				foreach ( var prototype in root.Descendants( "EntityPrototype" ) )
				{
					string kind = prototype.Get( "Class", "" );
					if ( kind is not ("Grunt" or "Civilian") ) continue;
					var properties = prototype.Child( "Properties" );
					string cdf = PakFile.Normalize( properties?.Get( "fileModel" ) ?? "" );
					if ( !cdf.EndsWith( ".cdf" ) || !CharacterDefinition.Usable( mount, cdf ) ) continue;

					string weapon = null;
					if ( properties.Get( "equip_EquipmentPack" ) is { Length: > 0 } packName && primaries.TryGetValue( packName, out var primary )
						&& mount.FileExists( $"scripts/entities/items/xml/weapons/{primary}.xml" ) )
						weapon = mount.AssetPath( $"weapons/{primary.ToLowerInvariant()}.prefab" );

					// The same look with the same gun is the same soldier to ask for.
					if ( !taken.Add( $"{cdf}|{weapon}" ) ) continue;

					string name = prototype.Get( "Name", "soldier" );
					string shortName = name[(name.LastIndexOfAny( new[] { '\\', '/' } ) + 1)..];
					bool friendly = string.Equals( properties.Get( "esFaction" ), "Players", StringComparison.OrdinalIgnoreCase );
					var perception = properties.Child( "Perception" );

					var entry = new Entry
					{
						Kind = kind == "Civilian" || weapon is null ? Kinds.Bystander : Kinds.Soldier,
						Title = $"{label}: {Pretty( shortName )}",
						Group = group,
						Faction = friendly ? Factions.Ally : Factions.Enemy,
						Cdf = cdf,
						Weapon = weapon,
						Health = properties.Child( "Damage" )?.GetFloat( "health", 180f ) ?? 180f,
						Sight = perception?.GetFloat( "sightrange", 70f ) ?? 70f,
						FieldOfView = Math.Clamp( perception?.GetFloat( "FOVPrimary", 80f ) ?? 80f, 60f, 180f ) * 1.6f,
					};

					// The game picks among numbered looks of the same soldier.
					int variations = properties.GetInt( "nModelVariations", 1 );
					if ( variations > 1 && cdf.Length > 7 && char.IsDigit( cdf[^5] ) && char.IsDigit( cdf[^6] ) )
					{
						for ( int i = 1; i <= Math.Min( variations, 12 ); i++ )
						{
							string other = $"{cdf[..^6]}{i:00}.cdf";
							if ( CharacterDefinition.Usable( mount, other ) ) entry.Variants.Add( other );
						}
					}

					string slug = Slug( shortName.Length > 0 ? name : "soldier" );
					string path = $"npcs/{group}/{slug}.prefab";
					for ( int n = 2; entries.Any( x => x.Path == path ); n++ ) path = $"npcs/{group}/{slug}_{n}.prefab";
					entries.Add( (path, entry) );
				}
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't read the soldiers: {e.Message}" );
		}

		foreach ( var (cdf, kind, walk, run, flee, health) in Animals )
		{
			if ( !CharacterDefinition.Usable( mount, cdf ) ) continue;
			string name = System.IO.Path.GetFileNameWithoutExtension( cdf );
			entries.Add( ($"npcs/animals/{name}.prefab", new Entry
			{
				Kind = kind, Title = "Animal: " + Pretty( name == "greatwhiteshark" ? "great_white_shark" : name ), Group = "animals",
				Faction = kind == Kinds.Shark ? Factions.Monster : Factions.Citizen,
				Cdf = cdf, Walk = walk, Run = run, FleeRange = flee, Health = health, Sight = kind == Kinds.Shark ? 40f : 20f,
				FieldOfView = 240f, Wander = kind == Kinds.Shark ? 1500f : 300f,
			}) );
		}

		foreach ( var (path, entry) in entries )
		{
			var loader = new NpcPrefab( entry );
			loader.Tags.Add( "npc" );
			context.Add( ResourceType.PrefabFile, path, loader );
		}

		return entries.Count;
	}

	static string Pretty( string text ) => string.Join( ' ', text.Replace( '_', ' ' ).Replace( '.', ' ' ).Split( ' ', StringSplitOptions.RemoveEmptyEntries )
		.Select( x => x.Length <= 3 && x.All( char.IsLetter ) && x.ToUpperInvariant() == x ? x : char.ToUpperInvariant( x[0] ) + x[1..] ) );

	static string Slug( string text ) => new string( text.ToLowerInvariant().Select( c => char.IsLetterOrDigit( c ) ? c : '_' ).ToArray() ).Trim( '_' );

	protected override object Load()
	{
		var e = _entry;
		string modelPath = Host.AssetPath( CharacterLoader.ModelPath( e.Cdf ) );
		var model = Model.Load( modelPath );
		if ( model is null || model.IsError ) return null;

		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", e.Title )
			.WithMetadata( "Group", Host.Title )
			.WithMetadata( "PreviewModel", modelPath );

		using ( builder.Scope() )
		{
			var root = new GameObject( false, e.Title );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( "npc" );

			var bounds = model.Bounds;
			float height = Math.Max( bounds.Maxs.z, 8f );
			float width = Math.Max( Math.Max( bounds.Size.x, bounds.Size.y ), 6f );
			bool human = e.Kind is Kinds.Soldier or Kinds.Bystander;
			bool swims = e.Kind == Kinds.Shark;

			var body = new GameObject( root, true, "Body" );
			var renderer = body.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			renderer.UseAnimGraph = false;
			renderer.CreateBoneObjects = human;
			renderer.Sequence.Name = "idle";

			var solid = new GameObject( root, true, "Collider" );
			var box = solid.AddComponent<BoxCollider>();
			if ( human )
			{
				box.Center = new Vector3( 0f, 0f, height * 0.5f );
				box.Scale = new Vector3( 24f, 24f, height );
			}
			else
			{
				box.Center = bounds.Center;
				box.Scale = bounds.Size * new Vector3( 0.8f, 0.8f, 1f );
			}

			if ( !swims )
			{
				var agent = root.AddComponent<NavMeshAgent>();
				agent.Height = height;
				agent.Radius = human ? 16f : Math.Clamp( width * 0.4f, 4f, 16f );
				agent.MaxSpeed = e.Run;
				agent.Acceleration = human ? 400f : 600f;
				agent.UpdatePosition = true;
				agent.UpdateRotation = false;
				agent.Separation = 0.25f;
			}

			BaseNpc npc;
			switch ( e.Kind )
			{
				case Kinds.Soldier:
				{
					var soldier = root.AddComponent<CrysisSoldier>();
					soldier.Faction = e.Faction;
					soldier.IdleBehaviour = BaseCombatNpc.IdleBehaviours.Patrol;
					soldier.PatrolRadius = 600f;
					soldier.Variants = e.Variants.Select( x => Model.Load( Host.AssetPath( CharacterLoader.ModelPath( x ) ) ) )
						.Where( x => x is not null && !x.IsError ).ToList();
					var weapon = e.Weapon is null ? null : GameObject.GetPrefab( e.Weapon );
					if ( weapon.IsValid() ) soldier.WeaponChoices = new List<GameObject> { weapon };
					npc = soldier;
					break;
				}
				case Kinds.Shark:
					npc = root.AddComponent<CrysisShark>();
					break;
				default:
				{
					var creature = root.AddComponent<CrysisCreature>();
					creature.FleeRange = e.FleeRange;
					creature.WanderRadius = e.Wander;
					creature.Shy = e.Kind == Kinds.Animal;
					npc = creature;
					break;
				}
			}

			npc.Renderer = renderer;
			npc.DisplayName = e.Title;
			npc.Health = Math.Clamp( e.Health * 0.5f, 5f, 600f );
			npc.MaxHealth = npc.Health;
			npc.EyeHeight = height * (human ? 0.93f : 0.6f);

			if ( swims )
			{
				var fly = root.AddComponent<FlyingLayer>();
				fly.Bounds = FlyingLayer.FlyingBounds.WaterOnly;
				fly.WalkSpeed = e.Walk;
				fly.RunSpeed = e.Run;
				fly.TurnSpeed = 1.5f;
				fly.Acceleration = 300f;
			}
			else
			{
				var navigation = root.AddComponent<NavigationLayer>();
				navigation.WalkSpeed = e.Walk;
				navigation.RunSpeed = e.Run;
				navigation.RunDistance = 200f;
				navigation.TurnSpeed = human ? 4f : 6f;
			}

			var animation = root.AddComponent<AnimationLayer>();
			animation.EnableFootstepSounds = false;

			var senses = root.AddComponent<SensesLayer>();
			senses.SightRange = e.Sight * GameMount.Scale;
			senses.HearingRange = human ? 1500f : 800f;
			senses.FieldOfView = e.FieldOfView;
			senses.Targets = SensesLayer.SenseTargets.Players | SensesLayer.SenseTargets.Npcs;

			var physics = root.AddComponent<Rigidbody>();
			physics.MotionEnabled = false;
			physics.Gravity = !swims;
			physics.MassOverride = human ? 90f : Math.Clamp( width * width * height / 5000f, 1f, 800f );
			physics.LinearDamping = 0.5f;
			physics.AngularDamping = 2f;
			physics.Locking = new PhysicsLock { Pitch = true, Roll = true };

			var animator = root.AddComponent<CharacterAnimator>();
			animator.Renderer = renderer;
			animator.WalkPace = e.Walk;
			animator.RunPace = e.Run;
			animator.RunAbove = (e.Walk + e.Run) * 0.5f;
			animator.StandBelow = Math.Max( e.Walk * 0.15f, 2f );
		}

		return builder.Create();
	}
}
