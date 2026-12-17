using System;
using System.Linq;
using Sandbox;
using CrysisMount.Hud;
using static CrysisMount.Formats.GfxFile;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	/// <summary>
	/// The game's own suit menu, the ring of four modes it brings up while the suit button is held. It is played
	/// out of the game's file as the game's script drives it (libs/ui/actionscript/hud_quickmenu.as): the mode
	/// pointed at is shown on its second frame, the rest on their first, and letting go picks the one pointed at.
	/// </summary>
	const string MenuFile = "libs/ui/hud_quickmenu.gfx";

	/// <summary>The game's name for each part of the ring, against the suit mode it picks.</summary>
	static readonly (string Part, SuitMode Mode)[] MenuParts =
	{
		( "Armor", SuitMode.Guard ),
		( "Speed", SuitMode.Dash ),
		( "Strength", SuitMode.Force ),
		( "Cloak", SuitMode.Veil ),
	};

	/// <summary>The menu's stage, in its own pixels (the file's 1280 by 720).</summary>
	const float MenuWidth = 1280f, MenuHeight = 720f;

	/// <summary>Held open by something other than the button, such as a test from the editor.</summary>
	bool _menuHeldElsewhere;

	MovieScreen _menu;
	bool _menuOpen, _menuPointer;
	int _menuPointed = -1;
	RealTimeSince _sinceMenu;
	Vector2 _menuMiddle;
	Vector2[] _menuWays;

	/// <summary>The suit button: the middle mouse button, as in the game, except while the tool gun is in hand, whose own menu sits on it.</summary>
	bool MenuHeld()
	{
		if ( _menuHeldElsewhere ) return true;
		if ( !Input.Down( "ToolMenu" ) ) return false;
		if ( !_player.IsValid() ) return true;

		foreach ( var held in _player.GameObject.Components.GetAll<BaseCombatWeapon>( FindMode.EnabledInSelfAndDescendants ) )
			if ( held.GameObject.Active && held.GetType().Name.Contains( "ToolGun", StringComparison.OrdinalIgnoreCase ) ) return false;
		return true;
	}

	void UpdateQuickMenu()
	{
		bool held = MenuHeld();

		if ( held && !_menuOpen ) OpenQuickMenu();
		else if ( !held && _menuOpen ) CloseQuickMenu( true );

		if ( !_menuOpen || _menu is null ) return;

		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		float scale = Screen.Height / MenuHeight;
		var stage = new Rect( MenuWidth * 0.5f - Screen.Width / scale * 0.5f, 0f, Screen.Width / scale, MenuHeight );

		// Which part the pointer is towards, seen from the middle of the ring; near the middle, none.
		var pointer = Mouse.Position / scale + stage.Position - _menuMiddle;
		int pointed = -1;
		if ( pointer.Length > 25f )
		{
			float best = float.MinValue;
			for ( int i = 0; i < _menuWays.Length; i++ )
			{
				float along = Vector2.Dot( pointer.Normal, _menuWays[i] );
				if ( along > best ) { best = along; pointed = i; }
			}
		}

		if ( pointed != _menuPointed && pointed >= 0 )
		{
			_menuPointed = pointed;
			MarkMenu();
			PlaySound( "interface/interface_combined/menu_rollover", 0.6f );
		}

		float fade = Math.Min( 1f, _sinceMenu * 8f );
		_menu.Draw( camera.Hud, stage, new Rect( 0f, 0f, Screen.Width, Screen.Height ), fade );
	}

	void OpenQuickMenu()
	{
		_menu ??= MovieScreen.Open( MenuFile );
		if ( _menu is null ) return;

		_menuOpen = true;
		_sinceMenu = 0f;

		var root = _menu.Root;

		// The game's script shows the pad's button hints only for a pad.
		foreach ( var hint in root.FindAll( "Controller_Button" ) ) hint.Hidden = true;
		root.Find( "Circle" )?.Clip?.GotoLabel( "green", false );

		// Where the ring's middle is and which way each of its parts lies from there, from where the file puts them.
		var circle = root.Find( "Circle" );
		_menuMiddle = circle is null ? new Vector2( MenuWidth * 0.5f, MenuHeight * 0.5f ) : new Vector2( circle.Matrix.Tx, circle.Matrix.Ty ) / 20f;
		_menuWays = new Vector2[MenuParts.Length];
		for ( int i = 0; i < MenuParts.Length; i++ )
		{
			var part = root.Find( MenuParts[i].Part );
			if ( part?.Clip is null ) continue;
			var first = part.Clip.Items.Values.FirstOrDefault();
			var local = first is null ? Vector2.Zero : new Vector2( first.Matrix.Tx, first.Matrix.Ty );
			var m = part.Matrix;
			var at = new Vector2( m.A * local.x + m.C * local.y + m.Tx, m.B * local.x + m.D * local.y + m.Ty ) / 20f;
			_menuWays[i] = ( at - _menuMiddle ).Normal;
		}

		// The game opens the menu on the mode the suit is in.
		_menuPointed = Array.FindIndex( MenuParts, x => x.Mode == Mode );
		MarkMenu();

		// The pointer starts in the middle of the screen, which is the middle of the ring.
		Mouse.Visibility = MouseVisibility.Visible;
		Mouse.Position = new Vector2( Screen.Width, Screen.Height ) * 0.5f + ( _menuMiddle - new Vector2( MenuWidth, MenuHeight ) * 0.5f ) * ( Screen.Height / MenuHeight );
		_menuPointer = true;

		PlaySound( "interface/interface_combined/menu_open", 0.7f );
	}

	/// <summary>Put the menu away; when <paramref name="choose"/>, the mode pointed at is taken.</summary>
	void CloseQuickMenu( bool choose )
	{
		if ( !_menuOpen ) return;
		_menuOpen = false;

		if ( _menuPointer )
		{
			_menuPointer = false;
			Mouse.Visibility = MouseVisibility.Auto;
		}

		if ( choose && _menuPointed >= 0 && MenuParts[_menuPointed].Mode != Mode ) SetMode( MenuParts[_menuPointed].Mode );
		else PlaySound( "interface/interface_combined/menu_close", 0.6f );
	}

	/// <summary>
	/// Each part of the ring on the frame the game's script gives it: the second for the one pointed at, the first
	/// for the rest, and the ring's pointer turned towards the one pointed at.
	/// </summary>
	void MarkMenu()
	{
		var root = _menu.Root;
		for ( int i = 0; i < MenuParts.Length; i++ )
		{
			var part = root.Find( MenuParts[i].Part )?.Clip;
			if ( part is null ) continue;
			part.Playing = false;
			part.Hold( i == _menuPointed ? 1 : 0 );
		}

		var indicator = root.Find( "Circle/Indicator" );
		if ( indicator is not null )
		{
			indicator.Hidden = _menuPointed < 0;
			if ( _menuPointed >= 0 )
			{
				// The pointer is drawn pointing up; it is turned to the part's side of the ring.
				var way = _menuWays[_menuPointed];
				float turn = MathF.Atan2( way.x, -way.y );
				float cos = MathF.Cos( turn ), sin = MathF.Sin( turn );
				indicator.Matrix = new Affine { A = cos, B = sin, C = -sin, D = cos, Tx = indicator.Matrix.Tx, Ty = indicator.Matrix.Ty };
			}
		}

		_menu.Touch();
	}
}
