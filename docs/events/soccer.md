# Soccer event (#509)

GLOSSARY: Soccer event, Pitch, Footballer. Data: `godot/shooter/data/soccer.json`. Logic: `godot/ShooterCore/Soccer/` (pure, seeded). Server: `godot/shooter/Net/Server/Soccer/SoccerServer.cs`.

## Start and end
- `/event soccer`: a match on the map's first pitch (`edits.json` `soccer_pitches`, baked to `soccer_pitch.json`). No pitch: refused.
- The pitch is drawn by the map loader (`MapLoader.SoccerPitch.cs`, geometry in `ShooterCore/Soccer/PitchMarkings.cs`): white lines 0.12 m on the terrain (outline, halfway, centre circle, spots, penalty and goal areas, scaled down on a small pitch), two goals (0.12 m posts and crossbar, 1.8 m grid net; colliders on the front posts and crossbar only), on client, server and viewer.
- `/soccer here`: TEST match on a 50 x 30 m pitch laid out across the admin's view (near touchline ~6 m ahead). `/soccer end`, `/soccer state`.
- Intel board: "Village football match" at the pitch centre until full time.
- Ends: full time (+20 s with the board up), `/event current end|cancel`, a new round, or every Footballer killed (silent). Never won, never pays XP.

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

## Wire (protocol 91)
- World entity 59 Footballer: owner = look, state = `FootballerState`, hp = alive | team << 1 | role << 2.
- World entity 62 ball: position = centre, state = `BallPossession`.
- Event 34 SoccerState (board + pitch; on change, every 10 s, to joiners; inactive = no match), 35 SoccerFx (kick, save, tackle, whistles, goal at a point).
