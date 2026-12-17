using System;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount.Weapons;

/// <summary>
/// A weapon you can pick up, built from one of the game's item scripts.
/// </summary>
public sealed class WeaponPrefab : ResourceLoader<GameMount>
{
	readonly WeaponDefinition _definition;

	public WeaponPrefab( WeaponDefinition definition ) => _definition = definition;

	/// <summary>
	/// Register every weapon the game's item scripts describe. Returns how many there were.
	/// </summary>
	public static int AddAll( GameMount mount, MountContext context )
	{
		int count = 0;
		foreach ( var script in mount.FilesIn( "scripts/entities/items/xml/weapons", ".xml" ).OrderBy( x => x ) )
		{
			try
			{
				var definition = WeaponDefinition.Read( mount, script );
				if ( definition is null ) continue;

				var loader = new WeaponPrefab( definition );
				loader.Tags.Add( "weapon" );
				context.Add( ResourceType.PrefabFile, $"weapons/{definition.Name.ToLowerInvariant()}.prefab", loader );
				count++;
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't read weapon {script}: {e.Message}" );
			}
		}

		return count;
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		if ( name is "view.prefab" or "held.prefab" )
		{
			type = ResourceType.PrefabFile;
			return new Presentation( _definition, name == "view.prefab" );
		}

		return base.ResolveChild( name, out type );
	}

	protected override object Load()
	{
		string modelPath = Host.AssetPath( GameMount.ModelPath( _definition.WorldModel ) );
		var model = Model.Load( modelPath );

		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", _definition.Name )
			.WithMetadata( "Group", Host.Title )
			.WithMetadata( "PreviewModel", modelPath );

		using ( builder.Scope() )
		{
			var root = new GameObject( false, _definition.Name );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( "nocollide_props" );

			var pickup = new GameObject( root, true, "Pickup model" );
			pickup.AddComponent<ModelRenderer>().Model = model;

			var bounds = model.Bounds;
			var collider = root.AddComponent<BoxCollider>();
			collider.Center = bounds.Center;
			collider.Scale = bounds.Size;
			root.AddComponent<Rigidbody>();

			var weapon = root.AddComponent<MountedWeapon>();
			weapon.DisplayName = _definition.Name;
			weapon.PreferredSlot = _definition.Slot;
			weapon.HoldType = _definition.HoldType;
			weapon.ViewModelPrefab = GameObject.GetPrefab( Path + "/view.prefab" );
			weapon.WorldModelPrefab = GameObject.GetPrefab( Path + "/held.prefab" );

			weapon.UsesAmmo = true;
			weapon.UsesClips = true;
			weapon.ClipMaxSize = _definition.ClipSize;
			weapon.StartingAmmo = _definition.ClipSize * 4;
			weapon.PrimaryDelay = 60f / _definition.RoundsPerMinute;
			weapon.PrimaryAutomatic = _definition.Automatic;
			weapon.ReloadTime = _definition.ReloadTime;
			weapon.DeployTime = 0.4f;

			// The game's soldiers carry the same guns: how they use them is worked out from what the gun is.
			weapon.UsableByNpcs = !_definition.Melee;
			bool lobs = _definition.ProjectileSpeed > 0f;
			weapon.Npc = new BaseCombatWeapon.NpcUsage
			{
				MinRange = lobs ? 400f : 0f,
				MaxRange = lobs ? 3000f : _definition.Pellets > 1 ? 900f : _definition.RoundsPerMinute < 150f ? 4000f : 2400f,
				BurstMin = _definition.Automatic ? 3 : 1,
				BurstMax = _definition.Automatic ? 8 : 2,
				RestMin = lobs ? 3f : 0.4f,
				RestMax = lobs ? 6f : 1.4f,
				SpreadScale = 1.5f,
				CanBePickedUp = true,
			};
			weapon.HoldBone = Characters.CharacterLoader.HoldBone;

			if ( _definition.Melee )
			{
				// Bare hands need nothing loaded; the blow is what the game's files say it is.
				weapon.UsesAmmo = false;
				weapon.UsesClips = false;
				weapon.Melee = true;
				weapon.MeleeDamage = _definition.MeleeDamage;
				weapon.MeleeRange = _definition.MeleeRange * GameMount.Scale;
				weapon.MeleeDelay = _definition.MeleeDelay;
				weapon.MeleeImpulse = _definition.MeleeImpulse;
				weapon.PrimaryDelay = _definition.MeleeDuration;
			}

			// The game's spread is in degrees of cone, damage in its own hit points - close enough to use as is.
			weapon.AiDamage = _definition.AiDamage;
			weapon.Ballistics = new BaseCombatWeapon.BallisticConfig
			{
				Damage = _definition.Damage * 0.35f,
				Pellets = _definition.Pellets,
				Range = 8192f,
				Radius = 1f,
				Force = 4f,
				SpreadBase = new Vector2( _definition.Spread, _definition.Spread ) * 0.5f,
				SpreadGrowth = new Vector2( 0.25f, 0.25f ),
				SpreadRecovery = 6f,
			};

			weapon.FireSounds = _definition.FireSounds;
			weapon.ReloadSounds = _definition.ReloadSounds;
			weapon.DrySound = _definition.DrySound;
			weapon.QuietFireSounds = _definition.QuietFireSounds;
			weapon.BuiltIn = _definition.BuiltIn.Select( x =>
			{
				var parts = x.Split( (char)124 );
				return $"{parts[0]}|{parts[1]}|{Host.AssetPath( GameMount.ModelPath( parts[2] ) )}|{( parts.Length > 3 ? parts[3] : parts[1] )}";
			} ).ToList();
			weapon.ProjectileModel = string.IsNullOrEmpty( _definition.ProjectileModel ) ? "" : Host.AssetPath( GameMount.ModelPath( _definition.ProjectileModel ) );
			weapon.ProjectileSpeed = _definition.ProjectileSpeed * GameMount.Scale;
			weapon.ProjectileGravity = _definition.ProjectileGravity * GameMount.Scale;
			weapon.ProjectileThrust = _definition.ProjectileThrust * GameMount.Scale;
			weapon.ProjectileLife = _definition.ProjectileLife;
			weapon.BlastRadius = _definition.BlastRadius * GameMount.Scale;
			weapon.BlastDamage = _definition.Damage * 0.6f;
			weapon.TrailEffect = _definition.TrailEffect;
			weapon.BlastEffect = _definition.BlastEffect;
			weapon.BlastSound = _definition.BlastSound;
			// Which of the mount's crosshairs suits it, going by what kind of weapon its numbers describe.
			weapon.CrosshairStyle = _definition.Melee ? "dot" : _definition.ProjectileSpeed > 0f ? "box"
				: _definition.Pellets > 1 ? "ring"
				: _definition.HoldType == WeaponHolds.Pistol ? "dot"
				: _definition.RoundsPerMinute < 150f ? "fine"
				: _definition.RoundsPerMinute > 850f ? "wide"
				: "cross";
			weapon.CrosshairGap = Math.Clamp( 4f + _definition.Spread * 2.5f, 4f, 26f );
			weapon.MuzzleEffect = _definition.MuzzleEffect;
			weapon.MuzzleBone = _definition.MuzzleBone;
			weapon.ShellEffect = _definition.ShellEffect;
			weapon.Ammo = _definition.AmmoType ?? "";
			weapon.ShellBone = _definition.ShellBone;
			weapon.FlashRadius = _definition.FlashRadius;
			weapon.Accessories = _definition.Accessories.Select( x =>
			{
				var parts = x.Split( '|' );
				return $"{parts[0]}|{parts[1]}|{Host.AssetPath( GameMount.ModelPath( parts[2] ) )}|{( parts.Length > 3 ? parts[3] : parts[1] )}";
			} ).ToList();
			weapon.Sights = _definition.Sights.Select( x =>
			{
				var parts = x.Split( '|' );
				if ( parts.Length > 4 && parts[3].Length > 0 ) parts[3] = Host.AssetPath( GameMount.ModelPath( parts[3] ) );
				return string.Join( "|", parts );
			} ).ToList();
			weapon.Kick = _definition.Pellets > 1 ? 2.2f : Math.Clamp( _definition.Damage / 90f, 0.3f, 2.5f );
			if ( _definition.HoldType == WeaponHolds.Pistol ) weapon.ViewOffset = new Vector3( 17f, -6f, -6f );
		}

		return builder.Create();
	}

	/// <summary>
	/// The model a weapon shows while it is held: in front of the eye, or in the holder's hand.
	/// </summary>
	sealed class Presentation : ResourceLoader<GameMount>
	{
		const string ArmsFile = "objects/weapons/arms_global/arms_nanosuit_us.chr";

		readonly WeaponDefinition _definition;
		readonly bool _view;

		public Presentation( WeaponDefinition definition, bool view )
		{
			_definition = definition;
			_view = view;
		}

		protected override object Load()
		{
			// The first person file is the detailed one; in the hand the lighter world model does.
			var model = Model.Load( Host.AssetPath( GameMount.ModelPath( _view ? _definition.ViewModel : _definition.WorldModel ) ) );

			var builder = new PrefabBuilder().WithName( Path );
			using ( builder.Scope() )
			{
				var root = new GameObject( false, _view ? "View model" : "Held model" );
				var visual = new GameObject( root, true, "Model" );

				// A model that came with a skeleton plays the game's own animations; a rigid one is moved by code.
				bool animated = _view && model.BoneCount > 0 && model.AnimationCount > 0;
				ModelRenderer renderer = animated ? visual.AddComponent<SkinnedModelRenderer>() : visual.AddComponent<ModelRenderer>();
				renderer.Model = model;
				if ( _view )
				{
					renderer.RenderOptions.Game = false;
					renderer.RenderOptions.Overlay = true;
					root.Tags.Add( "viewmodel" );
				}

				var muzzle = new GameObject( root, true, "Muzzle" );
				var term = model.Attachments?.All?.FirstOrDefault( x => x.Name == "weapon_term" );
				muzzle.LocalPosition = term is not null ? term.LocalTransform.Position : new Vector3( model.Bounds.Maxs.x, 0f, model.Bounds.Center.z );

				var presentation = root.AddComponent<BaseWeaponModel>();
				presentation.MuzzleGameObject = muzzle;

				if ( animated )
				{
					var skinned = (SkinnedModelRenderer)renderer;
					skinned.UseAnimGraph = false;
					var animator = root.AddComponent<WeaponAnimator>();
					animator.Renderer = skinned;
					animator.Muzzle = muzzle;

					AddBoneParts( visual, skinned );

					// The weapon's skeleton includes the arms that hold it; the arm model rides on those bones.
					// Bare hands are their own arms: a second pair laid over them would only double them.
				if ( Host.FileExists( ArmsFile ) && !_definition.ViewModel.Contains( "arms", StringComparison.OrdinalIgnoreCase ) )
					{
						var armsModel = Model.Load( Host.AssetPath( GameMount.ModelPath( ArmsFile ) ) );
						if ( armsModel.IsValid() && !armsModel.IsError && armsModel.BoneCount > 0 )
						{
							var arms = new GameObject( visual, true, "Arms" );
							var armsRenderer = arms.AddComponent<SkinnedModelRenderer>();
							armsRenderer.Model = armsModel;
							armsRenderer.UseAnimGraph = false;
							armsRenderer.BoneMergeTarget = skinned;
							armsRenderer.RenderOptions.Game = false;
							armsRenderer.RenderOptions.Overlay = true;
							arms.AddComponent<Suit.ArmsLook>().File = ArmsFile;
						}
					}
				}
			}

			return builder.Create();
		}

		/// <summary>
		/// The parts the game's character definition holds on bones of the first person model (the Hurricane's barrel
		/// and engine): each rides its bone, sitting on it as the definition places it with the model at rest.
		/// </summary>
		void AddBoneParts( GameObject visual, SkinnedModelRenderer skinned )
		{
			if ( string.IsNullOrEmpty( _definition.ViewParts ) ) return;
			var parts = Characters.CharacterDefinition.Read( Host, _definition.ViewParts );
			if ( parts is null || parts.Attachments.Count == 0 ) return;

			Formats.CgfFile skeleton;
			try { skeleton = new Formats.CgfFile( Host.ReadFile( _definition.ViewModel ) ); }
			catch ( Exception ) { return; }

			foreach ( var part in parts.Attachments )
			{
				if ( part.Skin || part.Face || string.IsNullOrEmpty( part.BoneName ) ) continue;
				var bone = skeleton.Bones.FirstOrDefault( x => string.Equals( x.Name, part.BoneName, StringComparison.OrdinalIgnoreCase ) );
				if ( bone is null || !Host.FileExists( part.Binding ) ) continue;
				if ( !System.Numerics.Matrix4x4.Decompose( bone.BoneToWorld, out _, out var boneRotation, out var bonePosition ) ) continue;

				var model = Model.Load( Host.AssetPath( GameMount.ModelPath( part.Binding ) ) );
				if ( !model.IsValid() || model.IsError ) continue;

				var atRest = new Transform( GameMount.ToScene( bonePosition ), GameMount.ToSceneRotation( boneRotation ) );
				var placed = new Transform( GameMount.ToScene( part.Position ), GameMount.ToSceneRotation( part.Rotation ) );

				var go = new GameObject( visual, true, $"Part {part.Name}" );
				var renderer = go.AddComponent<ModelRenderer>();
				renderer.Model = model;
				renderer.RenderOptions.Game = false;
				renderer.RenderOptions.Overlay = true;
				var rider = go.AddComponent<BoneRider>();
				rider.Renderer = skinned;
				rider.Bone = part.BoneName.ToLowerInvariant();
				// The definition places its parts in a frame of the model shifted from the one the model's bones are
				// kept in (the same shift for every part), and each part is made about its bone's pivot: so a part
				// sits right on its bone, turned as the definition turns it against the bone.
				rider.Offset = new global::Transform( Vector3.Zero, atRest.ToLocal( placed ).Rotation );
			}
		}
	}
}
