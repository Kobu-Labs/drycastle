# Event schedule

Starts Events with no admin. GLOSSARY "Event schedule". Numbers: `godot/shooter/data/events.json`.

- **Code.** Pure: `EventScheduler`, `EventScheduleFile` (`ShooterCore/Events/EventSchedule.cs`, tests `EventScheduleTests`). Server: `EventServer.Tick` (`Net/Server/RoundFlow/EventServer.cs`) asks it each tick and starts the drawn kind through the same handler table as `/event <kind>`, with a null admin (the handler's answers go to the server log, `server: event schedule: ...`).
- **Clock.** One countdown. First Event of a round: `first_min_minutes`..`first_max_minutes` (3..6) after the round starts. Later: `gap_min_minutes`..`gap_max_minutes` (10..20) after the last Event ended, whoever started it (schedule, admin, the harvester's own clock). Stands still while an Event runs, no round runs, or fewer than `min_humans` (1) humans are on.
- **Draw.** By `weights` (bigfoot, thieves, scud, soccer, mass; 0 or absent: never). Not the kind that ran last while another can be drawn.
- **Refusal.** A drawn kind whose start handler books no run (no pitch, no roads or navmesh, a Scud truck still out, the last Bigfoot still lying) is left out; another draw `retry_seconds` (30) later. All refused: all back in at the next retry.
- **Round end.** Ends the running Event as before (no reward); the clock restarts at the first delay.
- **Off.** `enabled: false`; and always on a server started with a smoke flag, `--loss-test` or `--perf-out`. `/event schedule` (state, time to the next draw), `/event schedule on|off` (session), `/event schedule now` (draw at once).
- **Not on it.** Harvester (`HarvesterDirector`: 12 min cooldown, then a rare roll; it does count as "an Event ran"), Demon (part of the Mass), Phoenix and Unicorn (wildlife, not Events), Rozhlas broadcasts.
- **Announcement.** Each kind's own: Thieves, Scud and Soccer put an Intel board entry up (toast, chat line, megaphones); the Mass rings the bells; the Bigfoot announces nothing.
- **Open.** A timed round (10 min) ends the Event with it: a draw late in the round is cut short. A scheduled Mass on a server whose navmesh is not built yet builds it (a pause of a few seconds).
