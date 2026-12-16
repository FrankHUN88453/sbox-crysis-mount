using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace CrysisMount.Weapons;

/// <summary>
/// Fitting things to the weapon. Hold the weapon up with T, pick with the arrow keys, fit or remove with Enter.
/// What can be fitted, where it sits and what it looks like all come from the game's item scripts.
/// </summary>
public sealed partial class MountedWeapon
{
	/// <summary>What can be fitted, as "name|bone|model".</summary>
	[Property] public List<string> Accessories { get; set; } = new();
	[Property] public List<string> QuietFireSounds { get; set; } = new();

	/// <summary>Parts the weapon always carries, such as its magazine, as "name|bone|model".</summary>
	[Property] public List<string> BuiltIn { get; set; } = new();

	/// <summary>Names of what is fitted right now, separated by commas.</summary>
	[Sync] public string Fitted { get; set; } = "";

	bool _fitting;
	int _choice;
	TimeSince _sinceFitting;
	readonly Dictionary<string, GameObject> _shown = new();
	readonly Dictionary<string, Rotation> _seats = new();
	RealTimeSince _sinceShown;
	SpotLight _lamp;

	public bool IsFitting => _fitting;

	bool IsFitted( string name ) => Fitted.Split( ',' ).Contains( name );

	static string Bone( string entry ) => entry.Split( '|' )[1];
	static string NameOf( string entry ) => entry.Split( '|' )[0];
	static string ModelOf( string entry ) => entry.Split( '|' )[2];

	/// <summary>Whether something sits on the muzzle, which quiets the shot.</summary>
	bool Quiet => Accessories.Any( x => IsFitted( NameOf( x ) ) && Bone( x ).Contains( "silencer" ) );

	/// <summary>Whether a sight is fitted, and how far it zooms.</summary>
	float SightZoom
	{
		get
		{
			foreach ( var entry in Accessories )
			{
				if ( !IsFitted( NameOf( entry ) ) ) continue;
				string name = NameOf( entry ).ToLowerInvariant();
				if ( name.Contains( "sniper" ) ) return 6f;
				if ( name.Contains( "assault" ) ) return 3f;
				if ( name.Contains( "reflex" ) ) return 1.6f;
			}
			return 1.25f;
		}
	}

	bool HasLamp => Accessories.Any( x => IsFitted( NameOf( x ) ) && NameOf( x ).Contains( "LAM", StringComparison.OrdinalIgnoreCase ) );

	void Toggle( string entry )
	{
		string name = NameOf( entry );
		var fitted = Fitted.Split( ',', StringSplitOptions.RemoveEmptyEntries ).ToList();

		if ( !fitted.Remove( name ) )
		{
			// One thing per mounting point.
			foreach ( var other in Accessories )
				if ( Bone( other ) == Bone( entry ) ) fitted.Remove( NameOf( other ) );
			fitted.Add( name );
		}

		Fitted = string.Join( ",", fitted );
		Play( $"mount://{GameMount.MountIdent}/sounds/weapons/weapons_accessories/change_firemode_01.vsnd", 0.8f, 1f );
	}

	/// <summary>Raise the weapon to fit things to it, or lower it again.</summary>
	public void SetFitting( bool fitting )
	{
		if ( _fitting == fitting ) return;

		_fitting = fitting;
		_sinceFitting = 0;
		Animator?.Hold( fitting ? "modify_layer" : null );
		Animator?.Play( 2f, fitting ? "enter_modify" : "leave_modify" );
	}

	void UpdateFitting()
	{
		if ( !IsProxy && Owner.IsValid() && Accessories.Count > 0 )
		{
			if ( Input.Keyboard.Pressed( "t" ) && !IsReloading ) SetFitting( !_fitting );

			if ( _fitting )
			{
				if ( Input.Keyboard.Pressed( "up" ) ) _choice = (_choice + Accessories.Count - 1) % Accessories.Count;
				if ( Input.Keyboard.Pressed( "down" ) ) _choice = (_choice + 1) % Accessories.Count;
				if ( Input.Keyboard.Pressed( "enter" ) ) Toggle( Accessories[_choice] );

				// The list can be worked with the mouse as well: the row under the pointer is the chosen one,
				// and a click fits it or takes it off.
				Mouse.Visibility = MouseVisibility.Visible;
				_pointerShown = true;
				int under = RowUnder( Mouse.Position );
				if ( under >= 0 )
				{
					_choice = under;
					if ( Input.Pressed( "attack1" ) ) Toggle( Accessories[_choice] );
				}

				DrawFittingList();
			}
			else if ( _pointerShown )
			{
				// Handed back only once, so that nothing else's wish for the pointer is overruled every frame.
				_pointerShown = false;
				Mouse.Visibility = MouseVisibility.Auto;
			}
		}

		UpdateAiming();
		ShowFitted();
	}

	/// <summary>For trying things out without a hand on the mouse: keeps the weapon raised to the eye.</summary>
	public static bool HoldAim { get; set; }

	bool _aiming;
	float _aim;
	float _baseFieldOfView;

	public bool IsAiming => _aiming;

	/// <summary>Which of the game's aiming poses fits what is on the weapon.</summary>
	string AimKind
	{
		get
		{
			foreach ( var entry in Accessories )
			{
				if ( !IsFitted( NameOf( entry ) ) ) continue;
				string name = NameOf( entry ).ToLowerInvariant();
				if ( name.Contains( "reflex" ) ) return "reflex";
				if ( name.Contains( "scope" ) ) return "scope";
			}

			return "ironsight";
		}
	}

	/// <summary>Holding the second attack button brings the weapon up to the eye, with the game's own animations.</summary>
	void UpdateAiming()
	{
		bool want = !IsProxy && Owner.IsValid() && ( Input.Down( "attack2" ) || HoldAim ) && !_fitting && !IsReloading;
		if ( want != _aiming )
		{
			_aiming = want;
			var animator = Animator;
			if ( animator.IsValid() )
			{
				string kind = AimKind;
				string rest = animator.FindWith( "idle", kind ) ?? animator.FindWith( "idle", "ironsight" );
				string move = animator.FindWith( want ? "zoom_in" : "zoom_out", kind ) ?? animator.FindWith( want ? "zoom_in" : "zoom_out", "ironsight" );
				animator.HoldNamed( want ? rest : null );

				// A reload takes the weapon down from the eye by itself: lowering it as well would play over the reload.
				if ( !IsReloading ) animator.PlayNamed( 2f, move );
			}
		}

		_aim = _aim.LerpTo( _aiming ? 1f : 0f, Math.Min( 1f, Time.Delta * 10f ) );
		LookThroughScope();
	}

	bool _through;
	static readonly Dictionary<string, Hud.MovieScreen> _scopeScreens = new();
	static RealTimeSince _scopeTried = 100f;
	static readonly Dictionary<string, Vector2> _scopeMiddle = new();

	/// <summary>The scope fitted, if one is: the game keeps a view through each kind in a file of its own.</summary>
	string ScopeFile
	{
		get
		{
			foreach ( var entry in Accessories )
			{
				string name = NameOf( entry ).ToLowerInvariant();
				if ( !IsFitted( NameOf( entry ) ) || !name.Contains( "scope" ) ) continue;
				return name.Contains( "sniper" ) ? "libs/ui/hud_scopesniper.gfx" : "libs/ui/hud_scopeassault.gfx";
			}

			return null;
		}
	}

	/// <summary>
	/// With the eye at a scope the weapon is put out of sight and the view through the scope is shown, out of
	/// the installed game's own file for that scope. Without such a file the weapon simply stays in view.
	/// </summary>
	void LookThroughScope()
	{
		string file = !IsProxy && _aim > 0.85f ? ScopeFile : null;
		Hud.MovieScreen screen = null;
		if ( file is not null && !_scopeScreens.TryGetValue( file, out screen ) && _scopeTried > 5f )
		{
			_scopeTried = 0f;
			screen = Hud.MovieScreen.Open( file );
			if ( screen is not null )
			{
				screen.Still = true;
				_scopeScreens[file] = screen;
			}
		}

		bool through = screen is not null && Scene.Camera.IsValid();
		if ( through != _through && ViewModel.IsValid() )
		{
			_through = through;
			// Faded out rather than switched off: the weapon's animations still have to run behind the scope.
			foreach ( var shown in ViewModel.Components.GetAll<ModelRenderer>( FindMode.EverythingInSelfAndDescendants ) )
				shown.Tint = through ? Color.White.WithAlpha( 0f ) : Color.White;
		}

		if ( !through ) return;

		// The movie's stage is 1024 by 768; on a wider screen more of it is shown to either side. The game
		// moves the picture to the middle of the screen in its own code; here that is done by where the
		// picture's ink turned out to lie the first time it was painted.
		float scale = Screen.Height / 768f;
		float wide = Screen.Width / scale;
		if ( screen.Opening is { } round && !_scopeMiddle.ContainsKey( file ) )
		{
			// The round of the scope belongs in the middle of the screen; the picture is painted again from there.
			_scopeMiddle[file] = new Vector2( ( round.x - Screen.Width * 0.5f ) / scale, ( round.y - Screen.Height * 0.5f ) / scale );
			screen.Touch();
		}
		_scopeMiddle.TryGetValue( file, out var shift );

		var hud = Scene.Camera.Hud;
		var all = new Rect( 0f, 0f, Screen.Width, Screen.Height );
		screen.Draw( hud, new Rect( 512f - wide * 0.5f + shift.x, shift.y, wide, 768f ), all );

		// Whatever the picture leaves bare at the edges of a wide screen is closed off like the rest of the surround.
		if ( screen.Ink is { } drawn && _scopeMiddle.ContainsKey( file ) )
		{
			var dark = Color.Black.WithAlpha( 0.55f );
			var none = Vector4.Zero;
			var clear = Color.Transparent;
			foreach ( var rect in new[]
			{
				new Rect( 0f, 0f, drawn.Left, Screen.Height ),
				new Rect( drawn.Right, 0f, Screen.Width - drawn.Right, Screen.Height ),
				new Rect( drawn.Left, 0f, drawn.Width, drawn.Top ),
				new Rect( drawn.Left, drawn.Bottom, drawn.Width, Screen.Height - drawn.Bottom ),
			} )
			{
				if ( rect.Width <= 0.5f || rect.Height <= 0.5f ) continue;
				var bare = rect;
				hud.DrawRect( bare, dark, none, none, clear );
			}
		}
	}

	/// <summary>Keeps a model on its bone for everything that is fitted, and removes the rest.</summary>
	void ShowFitted()
	{
		var renderer = ViewModel.IsValid() ? ViewModel.Components.Get<SkinnedModelRenderer>( FindMode.EverythingInSelfAndDescendants ) : null;

		foreach ( var entry in Accessories.Concat( BuiltIn ) )
		{
			string name = NameOf( entry );
			bool always = BuiltIn.Contains( entry );
			bool wanted = renderer.IsValid() && ( always || IsFitted( name ) );
			_shown.TryGetValue( name, out var shown );

			if ( !wanted )
			{
				if ( shown.IsValid() ) shown.Destroy();
				_shown.Remove( name );
				continue;
			}

			if ( !shown.IsValid() )
			{
				_sinceShown = 0;
				shown = new GameObject( true, "Fitted " + name );
				shown.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				shown.Tags.Add( "viewmodel" );
				var model = shown.AddComponent<ModelRenderer>();
				model.Model = Model.Load( ModelOf( entry ) );
				model.RenderOptions.Game = false;
				model.RenderOptions.Overlay = true;
				_shown[name] = shown;
			}

			if ( renderer.TryGetBoneTransform( Bone( entry ), out var bone ) )
			{
				// The part rides on the weapon's model: the view is moved after this each frame, and a part left
				// standing in the world would trail a frame behind every turn of the head. Bone and model are read
				// at the same moment, so where the bone is against the model holds whatever the model does next.
				if ( shown.Parent != renderer.GameObject ) shown.SetParent( renderer.GameObject, false );
				if ( SeatOnBone )
				{
					var against = renderer.WorldTransform.ToLocal( bone );
					shown.LocalPosition = against.Position;
					shown.LocalRotation = against.Rotation;
					continue;
				}

				shown.WorldPosition = bone.Position;

				// A magazine is handled during a reload, so it turns with its own bone.
				var own = always ? renderer.Model.Bones.GetBone( Bone( entry ) ) : null;
				// Measured on the rifle: a silencer or a scope set on its bone lies along the barrel to a tenth of a
				// degree, while one turned with the weapon's body alone lies a quarter turn across it.
				if ( SeatOnBone )
				{
					// The part was modelled about its own mounting point, so it simply sits on its bone and goes where that goes.
					shown.WorldRotation = bone.Rotation;
					continue;
				}

				if ( own is not null )
				{
					// How it sits on the weapon is learned while the weapon is simply held: there it faces the way
					// the weapon's body does. From then on it keeps that seat on its own bone, wherever the hand takes it.
					if ( !_seats.ContainsKey( name ) && Animator.IsValid() && Animator.Resting && !IsReloading && _sinceShown > 0.8f
						&& own.Parent is not null && renderer.TryGetBoneTransform( own.Parent.Name, out var held ) )
						_seats[name] = bone.Rotation.Inverse * ( held.Rotation * BindRotation( own.Parent ).Inverse );

					if ( _seats.TryGetValue( name, out var seat ) )
					{
						shown.WorldRotation = bone.Rotation * seat;
						continue;
					}
				}

				// The mounting bone says where; which way the part faces follows the body of the weapon it sits on,
				// since both were modelled facing the same way.
				var body = renderer.Model.Bones.GetBone( Bone( entry ) )?.Parent;
				if ( body is not null && renderer.TryGetBoneTransform( body.Name, out var bodyNow ) )
					shown.WorldRotation = bodyNow.Rotation * BindRotation( body ).Inverse;
				else
					shown.WorldRotation = renderer.WorldRotation;
			}
		}

		// A fitted lamp lights what the weapon points at.
		bool lamp = HasLamp && Owner.IsValid() && ViewModel.IsValid();
		if ( lamp && !_lamp.IsValid() )
		{
			var holder = new GameObject( true, "Weapon lamp" );
			holder.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			_lamp = holder.AddComponent<SpotLight>();
			_lamp.Radius = 900f;
			_lamp.ConeOuter = 28f;
			_lamp.ConeInner = 14f;
			_lamp.LightColor = new Color( 1f, 0.96f, 0.88f ) * 4f;
		}
		else if ( !lamp && _lamp.IsValid() )
		{
			_lamp.GameObject.Destroy();
			_lamp = null;
		}

		if ( _lamp.IsValid() && Scene.Camera.IsValid() )
		{
			_lamp.WorldPosition = Scene.Camera.WorldPosition + Scene.Camera.WorldRotation.Forward * 12f;
			_lamp.WorldRotation = Scene.Camera.WorldRotation;
		}
	}

	/// <summary>Which way a bone faces in the model's own pose.</summary>
	/// <summary>Whether a built in part takes its facing straight from its bone. Off falls back to the facing learned at rest.</summary>
	public static bool SeatOnBone { get; set; } = true;

	static Rotation BindRotation( BoneCollection.Bone bone )
	{
		var rotation = bone.LocalTransform.Rotation;
		for ( var parent = bone.Parent; parent is not null; parent = parent.Parent )
			rotation = parent.LocalTransform.Rotation * rotation;
		return rotation;
	}

	/// <summary>
	/// Which frame of the game's crosshair movie goes with each of this mount's kinds of crosshair. The game
	/// picks its crosshair in its own code, not in a file, so which goes with what is this mount's choice.
	/// </summary>
	public static Dictionary<string, int> GameCrosshairFrames { get; } = new()
	{
		["cross"] = 0, ["dot"] = 5, ["ring"] = 1, ["wide"] = 6, ["fine"] = 3, ["box"] = 2,
	};

	/// <summary>For trying the frames out: shows this frame of the game's crosshair movie whatever the weapon. Below zero is off.</summary>
	public static int ForceGameCrosshair { get; set; } = -1;

	static Hud.MovieScreen _crossScreen;
	static RealTimeSince _crossTried = 100f;
	static int _crossShows = -1;

	/// <summary>What the crosshair drawing last did, for finding out why one doesn't show.</summary>
	public static string CrosshairTrace { get; private set; } = "never asked";

	bool DrawGameCrosshair( Vector2 center, float fade )
	{
		CrosshairTrace = $"asked: use {Suit.ExoSuit.UseGameScreen} owner {Owner.IsValid()} movie {_crossScreen is not null} centre {center} fade {fade}";
		if ( !Suit.ExoSuit.UseGameScreen || !Owner.IsValid() || !Suit.ExoSuit.Of( Owner.GameObject ).IsValid() ) return false;

		// Asked for again now and then while there is none: one that was open can be lost when the code is reloaded.
		if ( _crossScreen is null && _crossTried > 5f )
		{
			_crossTried = 0f;
			_crossScreen = Hud.MovieScreen.Open( "libs/ui/hud_crosshair.gfx" );
			if ( _crossScreen is not null )
			{
				// Only the crosshair itself is wanted out of this movie; its other parts answer to things the game does.
				foreach ( var name in new[] { "DamageDirection", "Line", "RootFriendlyCross", "RootInteractiveIcons" } )
					foreach ( var part in _crossScreen.Root.Items.Values )
						if ( string.Equals( part.Name, name, StringComparison.OrdinalIgnoreCase ) ) part.Hidden = true;
			}
		}

		var camera = Scene.Camera;
		var screen = _crossScreen;
		if ( screen is null || !camera.IsValid() ) return false;

		int frame = ForceGameCrosshair >= 0 ? ForceGameCrosshair : GameCrosshairFrames.GetValueOrDefault( CrosshairStyle, 0 );
		if ( frame != _crossShows )
		{
			_crossShows = frame;
			screen.Root.Find( "Root" )?.Clip?.Hold( frame );
			screen.Touch();
		}

		// The movie's stage is 1024 by 768 with the crosshair at its middle.
		float scale = Screen.Height / 768f;
		const float Half = 64f;
		var stage = new Rect( 512f - Half, 384f - Half, Half * 2f, Half * 2f );
		float size = MathF.Round( Half * 2f * scale );
		screen.Draw( camera.Hud, stage, new Rect( MathF.Round( center.x - size * 0.5f ), MathF.Round( center.y - size * 0.5f ), size, size ), Math.Clamp( fade, 0f, 1f ) );
		return true;
	}

	/// <summary>Which of this mount's crosshairs the weapon shows: dot, cross, wide, fine, ring or box.</summary>
	[Property] public string CrosshairStyle { get; set; } = "cross";

	/// <summary>How far apart the crosshair stands when the weapon is at rest, in pixels at 1080 lines.</summary>
	[Property] public float CrosshairGap { get; set; } = 7f;

	/// <summary>
	/// Each kind of weapon has a crosshair of its own, all drawn by this mount from plain strokes: a dot for
	/// pistols, a cross for rifles, a wider one for machine guns, a fine long one for marksman rifles, a ring of
	/// ticks for shotguns and corner brackets for launchers. It opens up with each shot and is put away while
	/// the weapon is raised to the eye or held up for fitting.
	/// </summary>
	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		if ( _fitting || _aim > 0.5f ) return;

		// With the suit on, the crosshair is the one the installed game keeps in its own files for this kind of weapon.
		if ( DrawGameCrosshair( center, 1f - _aim * 2f ) ) return;

		float scale = Screen.Height / 1080f;
		float fade = 1f - _aim * 2f;
		float gap = ( CrosshairGap + _kick * 12f ) * scale;
		float thin = MathF.Max( 1f, 2f * scale );
		// The strokes are gathered first and drawn at the end.
		var strokes = new List<Rect>();
		void Stroke( float x, float y, float width, float height ) =>
			strokes.Add( new Rect( center.x + x - width * 0.5f, center.y + y - height * 0.5f, width, height ) );

		void Cross( float length, bool top )
		{
			Stroke( -gap - length * 0.5f, 0f, length, thin );
			Stroke( gap + length * 0.5f, 0f, length, thin );
			Stroke( 0f, gap + length * 0.5f, thin, length );
			if ( top ) Stroke( 0f, -gap - length * 0.5f, thin, length );
		}

		switch ( CrosshairStyle )
		{
			case "dot":
				Stroke( 0f, 0f, thin * 1.5f, thin * 1.5f );
				Cross( 4f * scale, false );
				break;

			case "wide":
				Cross( 12f * scale, true );
				Stroke( 0f, 0f, thin, thin );
				break;

			case "fine":
				// Long hairlines that stop short of the middle, with nothing at the point of aim.
				thin = MathF.Max( 1f, scale );
				Cross( 22f * scale, true );
				break;

			case "ring":
				// Ticks standing round the spread of the shot.
				for ( int i = 0; i < 8; i++ )
				{
					float angle = i * MathF.PI / 4f;
					float radius = gap + 8f * scale;
					Stroke( MathF.Cos( angle ) * radius, MathF.Sin( angle ) * radius, thin * 1.5f, thin * 1.5f );
				}
				Stroke( 0f, 0f, thin, thin );
				break;

			case "box":
			{
				// Four corners of a frame.
				float half = gap + 10f * scale, arm = 9f * scale;
				for ( int sx = -1; sx <= 1; sx += 2 )
				for ( int sy = -1; sy <= 1; sy += 2 )
				{
					Stroke( sx * ( half - arm * 0.5f ), sy * half, arm, thin );
					Stroke( sx * half, sy * ( half - arm * 0.5f ), thin, arm );
				}
				Stroke( 0f, 0f, thin, thin );
				break;
			}

			default:
				Cross( 8f * scale, true );
				Stroke( 0f, 0f, thin, thin );
				break;
		}

		painter.Fill = Color.White.WithAlpha( 0.85f * fade );
		foreach ( var stroke in strokes ) painter.Rect( stroke, 0f );
	}
	void ClearFitted()
	{
		_seats.Clear();
		foreach ( var shown in _shown.Values )
			if ( shown.IsValid() ) shown.Destroy();
		_shown.Clear();

		if ( _lamp.IsValid() ) _lamp.GameObject.Destroy();
		_lamp = null;
		_fitting = false;

		// A weapon put away while its list is open gives the pointer back.
		if ( _pointerShown )
		{
			_pointerShown = false;
			Mouse.Visibility = MouseVisibility.Auto;
		}
	}

	bool _pointerShown;

	/// <summary>Where the list stands on the screen: its left edge, its top, how wide it is and how tall a row.</summary>
	(float Left, float Top, float Width, float RowHeight) ListPlace()
	{
		float scale = Screen.Height / 1080f;
		float rowHeight = 34f * scale, width = 300f * scale;
		return (Screen.Width * 0.5f - width - 120f * scale, Screen.Height * 0.5f - Accessories.Count * rowHeight * 0.5f, width, rowHeight);
	}

	/// <summary>Which row of the list a point of the screen lies on, or -1 for none.</summary>
	int RowUnder( Vector2 point )
	{
		var (left, top, width, rowHeight) = ListPlace();
		if ( point.x < left || point.x > left + width || point.y < top ) return -1;
		int row = (int)( ( point.y - top ) / rowHeight );
		return row < Accessories.Count ? row : -1;
	}

	/// <summary>The list of what can be fitted, beside the raised weapon.</summary>
	void DrawFittingList()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		float scale = Screen.Height / 1080f;
		var (left, top, width, rowHeight) = ListPlace();
		float fade = Math.Min( 1f, _sinceFitting * 5f );

		using var painter = camera.BeginHud();
		painter.Opacity = fade;

		for ( int i = 0; i < Accessories.Count; i++ )
		{
			string name = NameOf( Accessories[i] );
			bool on = IsFitted( name ), chosen = i == _choice;
			var row = new Rect( left, top + i * rowHeight, width, rowHeight - 4f * scale );

			painter.Fill = Color.Black.WithAlpha( chosen ? 0.6f : 0.3f );
			painter.Rect( row, 3f * scale );

			painter.Fill = on ? new Color( 0.35f, 0.85f, 0.78f ) : Color.White.WithAlpha( 0.25f );
			painter.Rect( new Rect( row.Left + 8f * scale, row.Top + 8f * scale, 14f * scale, row.Height - 16f * scale ), 2f * scale );

			painter.TextStyle = TextStyle.Default with
			{
				FontSize = 16f * scale,
				Color = chosen ? Color.White : Color.White.WithAlpha( 0.65f ),
				Alignment = TextFlag.LeftCenter,
			};
			painter.Text( name, new Rect( row.Left + 32f * scale, row.Top, row.Width - 40f * scale, row.Height ) );
		}

		painter.TextStyle = TextStyle.Default with { FontSize = 13f * scale, Color = Color.White.WithAlpha( 0.5f ), Alignment = TextFlag.LeftTop };
		painter.Text( "Click  ·  ↑ ↓  Enter  ·  T", new Rect( left, top + Accessories.Count * rowHeight + 6f * scale, width, 24f * scale ) );
	}
}
