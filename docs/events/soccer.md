# Soccer event (#509)

GLOSSARY: Soccer event, Pitch, Footballer. Data: `godot/shooter/data/soccer.json`. Logic: `godot/ShooterCore/Soccer/` (pure, seeded). Server: `godot/shooter/Net/Server/Soccer/SoccerServer.cs`.

## Start and end
- `/event soccer`: a match on the map's first pitch (`edits.json` `soccer_pitches`, baked to `soccer_pitch.json`). No pitch: refused.
- The pitch is drawn by the map loader (`MapLoader.SoccerPitch.cs`, geometry in `ShooterCore/Soccer/PitchMarkings.cs`): white lines 0.12 m on the terrain (outline, halfway, centre circle, spots, penalty and goal areas, scaled down on a small pitch), two goals (0.12 m posts and crossbar, 1.8 m grid net; colliders on the front posts and crossbar only), on client, server and viewer.
- The teams run onto the pitch from outside its +y touchline (the stand side, `walk_on_m` 4 m out) to their kickoff spots, so there is movement from the first second; the taker passes when all are in place (at least `kick_off_min_seconds`). `walk_on_m` 0 puts them on their spots at once.
- Starting it also announces the Event: toast, chat line and the Rozhlas megaphone recording (client-side `Rozhlas.PlayAnnouncement`, from `IntelServer.Announce`), as for every Event; it is not a scheduled broadcast and does not touch the server's rozhlas phase.
- `/soccer here`: TEST match on a 50 x 30 m pitch laid out across the admin's view (near touchline ~6 m ahead). `/soccer end`, `/soccer state`.
- Intel board: "Village football match" at the pitch centre until full time.
- Ends: full time (+20 s with the board up), `/event current end|cancel`, a new round, or every Footballer killed (silent). Never won, never pays XP.

## Scoreboard (client, `Soccer/Scoreboard.cs`, `ShooterCore/Soccer/ScoreboardRaster.cs`)
- A black panel (5 x 2.5 m, thin dark frame) on two posts, 3.5 m outside the pitch's -y touchline in the middle of it, facing +y, the stand and clubhouse side. Placed from the pitch (centre, yaw, width) of the board message, so it follows a moved pitch; its feet are on the map's ground.
- The face is one 512 x 256 texture drawn by `ScoreboardRaster` (pure, tested): top row home score in red dots in a dark inset, white bold D, a small inset with a red colon, white bold H, away score in an inset; bottom middle the minute in amber dots with the minute mark in an inset, white "min." to its right. Unlit dots are dark red / dark amber. A leading zero stays dark. Scores clamp at 99.
- The minute is the share of the match played, shown as 0..90 (`MinuteOf`; a 5 minute match runs 0' to 90'). Redrawn only when the score or the minute changes (a few times a minute); an unshaded material, so it reads at night. Culled beyond 250 m by visibility range.
- It exists only while a match is on and for the 20 s after full time (the board message is the whole lifecycle); no match: no board (not 0:0). No HUD scoreboard.

## Match (`SoccerMatch`)
- 5 + keeper a side; formation 2-2-1; phases KickOff, Play, Out, Goal, FullTime (`Soccer.Phase`); clock `match_seconds` (300).
- Chaser per team = soonest interceptor of the 3 s ball forecast; others hold formation shifted with the ball.
- Trap (skill, ball speed) -> dribble (ball at the feet) -> shoot / pass / clear / go on; tackles; heavy touches; aim, power and miskick errors from skill and pressure.
- Keeper: guards the line, comes out in its box, one save roll per strike (`keeper_save_chance` 0.5 against players), holds then distributes.
- Out: nearest outfield Footballer fetches and passes in; beyond `fetch_max_m` or `out_max_seconds`: reset to the centre spot.

## Players and the ball
- The ball bounces off the posts and the crossbar (`frame_bounce` 0.6; moved in steps of at most 8 cm so a hard shot cannot pass through); a rebound is a new strike (another keeper roll).
- Bullets and pellets through the ball push it along their path (7 m/s each); blasts push it away; a vehicle that drives into it sends it on at 1.25x its speed; a player on foot running into it nudges it.
- Any goal counts on the board for the team attacking that goal. A goal whose last touch was a player's: chat line, and with `futbalitrine_chance` (0.5) futbalitrine lies in the goal (dynamic Mineral node, 60 s).
- Footballers: hit ids `CitizenRules.FirstFootballerHitId` (100 ids before the Urad workers'), one hit kills, hit marker only, run over like citizens.

## Client load
- First match used to hitch the client: 12 bodies built in the frame their spawn events arrived, each reading its peasant model, about 18 clip GLBs and a 1024 px atlas from disk on the main thread, and the old board built a SubViewport with a Control tree.
- Now: `FootballerView.Prefetch` (from `Shooter.PrefetchWarmModels`) reads models, clips and atlases on workers; `FootballerView.WarmSteps` (in `Shooter.WarmSteps`, behind the menu) builds a throwaway body per model, loads the kit and ball shaders and uploads all 15 atlases; `SoccerClient` builds the spawned bodies a few a frame (3 ms budget, at least one).

## Wire (protocol 92)
- World entity 59 Footballer: owner = look, state = `FootballerState`, hp = alive | team << 1 | role << 2.
- World entity 62 ball: position = centre, state = `BallPossession`.
- Event 34 SoccerState (board + pitch; on change, every 10 s, to joiners; inactive = no match), 35 SoccerFx (kick, save, tackle, whistles, goal at a point).
