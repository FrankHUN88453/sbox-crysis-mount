using System;
using Sandbox;
using Sandbox.Npcs;
using CrysisMount.Hud;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	/// <summary>
	/// The game's sign under the crosshair for what the off hand can take (libs/ui/hud_interactiveicons.gfx): its
	/// pickup icon for things to pick up, its grab icon for soldiers to take by the throat, with the game's words.
	/// </summary>
	const string InteractIconsFile = "libs/ui/hud_interactiveicons.gfx";

	MovieScreen _interactIcons;
	string _interactShown;

	/// <summary>What the eye rests on that the off hand can take now: "pickup", "grab", or nothing.</summary>
	string InteractionInView()
	{
		if ( !_player.IsValid() || Holding ) return null;

		var eye = _player.EyeTransform;
		var hit = Scene.Trace.Ray( eye.Position, eye.Position + eye.Rotation.Forward * ( GrabReach * GameMount.Scale + 24f ) )
			.IgnoreGameObjectHierarchy( _player.GameObject )
			.WithoutTags( "trigger", "viewmodel" )
			.Run();
		if ( !hit.Hit || hit.GameObject is null ) return null;

		var thing = hit.GameObject.Components.GetInAncestorsOrSelf<Items.Pickable>();
		if ( thing.IsValid() && CanPickUp( thing ) ) return "pickup";

		var soldier = hit.GameObject.Components.GetInAncestorsOrSelf<Characters.CrysisSoldier>();
		if ( soldier.IsValid() && !soldier.Friendly && CanGrab( soldier ) ) return "grab";
		return null;
	}

	void DrawInteractIcon( CameraComponent camera )
	{
		var kind = InteractionInView();
		if ( kind is null ) { _interactShown = null; return; }

		_interactIcons ??= MovieScreen.Open( InteractIconsFile );
		if ( _interactIcons is null ) return;

		var root = _interactIcons.Root;
		var icons = root.Find( "Root" )?.Clip?.Find( "Icons" );
		if ( icons?.Clip is null ) return;

		if ( _interactShown != kind )
		{
			_interactShown = kind;
			icons.Clip.GotoLabel( kind, false );
			var words = icons.Clip.Find( "InterActiveText" );
			if ( words is not null ) words.Text = GameTexts.Find( kind == "grab" ? "grab_enemy" : "grab_object" ) ?? "";
		}

		// The movie's second, unnamed sign is the game's spare: only the one under the crosshair is shown.
		var spare = root.Find( "Icon" );
		if ( spare is not null ) spare.Hidden = true;

		float scale = Screen.Height / 768f;
		var stage = new Rect( 512f - Screen.Width / scale * 0.5f, 0f, Screen.Width / scale, 768f );
		_interactIcons.Touch();
		_interactIcons.Draw( camera.Hud, stage, new Rect( 0f, 0f, Screen.Width, Screen.Height ) );
	}
}
