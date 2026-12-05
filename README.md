<p align="center"><img src="assets/badge-256.png" width="128" alt=""></p>

# Heimdall

A voice assistant for A Township Tale server admins. Say "Heimdall" and what you want, and Heimdall does it and
answers out loud.

- "Get me to the mines." "Teleport me to the blacksmith's." "Bring Bob to me."
- "Who's online?" "Who's closest to me?" "Is anyone between layers 50 and 100?"
- "Send him to the mines", "kill that guy", "give her an apple" while pointing at someone (or looking at them).
- "Feed everyone in the forest." "Remember this spot as the farm." "Give me an apple."
- "Give me 40 stone." "Give me 100 iron ore in pouches." "Give me five apples, loose."
- "Give me a medium metal handle." "Give me ten valyum ingots." It knows the names players and the [wiki](https://townshiptale.wiki.gg/) use, not just the game's own, and names speech gets wrong ("Valyrian", "valium" and "Ebonsteel" are all Valyan).
- "Take me home" (your respawn point), "make this my home", "undo that", "clear up around me" (only what Heimdall made).
- "Spawn three turabada around me." "Give me Stormbreaker" (with the Runeforged mod, once called Mjolnir).

A small speech recogniser (Vosk) listens for the name on your own PC, so nothing goes anywhere until you say it. It knows a few ways different voices come out ("haim doll",
"hime dull", "hindle") and matches anything that sounds like Heimdall.

It runs on Google's Gemini Live API, which listens, decides and speaks in one go. The server holds the API key and
does the thinking. Your game sends nothing until it hears the name, and plays the answer to you alone. (Holding an
empty hand to your mouth, where you'd eat, works too with `Gesture = true`.)

Heimdall is off on each PC until you turn it on: press **Heimdall is off** on its tablet app, or set `On = true`. Off,
nothing listens: no wake word, no talk button, no key, and the mic stays closed.

Or double-press the trackpad (Index) or trigger (Touch) on an empty hand and speak, with no name needed (`TalkButton`).
Or look up at the sky and speak (`SkyLook`, off by default); look away again before the next one.
When Heimdall answers with a question ("which handle?"), it listens for your answer straight away. Both controllers buzz when it starts listening (`Buzz`).

Teleports come with [Runeworks](https://github.com/ChatonIsHere/Runeworks) effects: the Bifrost comes down on each
player as a column of swirling rainbow, carries them up into the sky (`BifrostLift`, 30 m; 0 for none) and they're
gone; at the other end it comes down again and lowers them gently to the ground, with no fall damage. Where it touches
down it burns its mark into the ground, glowing with embers for a few seconds and fading after 30. A kill comes with a bolt of lightning, a kick or ban with a puff of smoke, a heal
or feed with a little holy light, and a given item with a small puff.

"Open the Bifrost" (or "Bifrost John", "open the Bifrost on John") opens a bridge of rainbow glass (8 m wide,
120 m long) high over the town (`BifrostHeight`, 250 m above the ground). Everyone and everything within `BifrostRadius` (4 m) of you, or of the player
you name, goes up the Bifrost to it, keeping their places: players, creatures and loose items. It's a temporary place
for admins, drawn from above only so nobody below sees it, and it's taken away once nobody has been on it for 20
seconds. Ask Heimdall to teleport you anywhere to leave, or to "send us back" to where the Bifrost took you from.

Experimental, for admins (`SelfBifrost`): raise both arms up and out in a V and hold for two seconds; the controllers
rumble and your hands spark; clap above your head and the Bifrost opens on you. On the bridge, point with an outstretched hand: a laser
(only you see it) shows where you'd land, through the bridge to the ground. Pull that hand's trigger to go down there,
with everyone near you on the bridge. Point up (a gold laser) and pull it to go back where the Bifrost took you from.

Heimdall keeps it short. When you can see the result (the item in your hand, being somewhere else, the tablet
opening, someone appearing next to you), he says nothing at all, which also saves a turn of tokens. He speaks when
something failed or happened out of your sight, such as sending someone far away somewhere else. He still asks when
a request is unclear: out loud, with the choices on the tablet too. Answer either way and the other goes away.

The mic hears more than questions. A cough, a click or a single stray word isn't sent or acted on, and when Heimdall
hears you talking to someone else or about him, he ignores it and says nothing. The tablet's home page shows what was
ignored.

Downed players (knocked down, waiting for someone to revive them with crystals) can't be healed back up. Say "revive
Bob": Heimdall completes the revive the way the crystals do, then tops their health up.

Some effects are only for you:

- A buzz in both controllers when Heimdall starts listening (`Buzz`); a rune circle over your left hand is off by default (`Cue`).
- A ring under whoever "that guy" turns out to be. When several people are in the cone, each gets a numbered ring to
  match the choices on your tablet.
- A compass circle where you save a place. Say "and mark it" to leave one there that everyone sees until the place is
  forgotten.
- "Show me the places" puts a beam of light over each place within 500 m for 15 s.

## Dependencies

| Dependency | Where | | What for |
| --- | --- | --- | --- |
| [Runeworks](https://github.com/ChatonIsHere/Runeworks) | client and server | required | the Bifrost, the listening cue and the other effects |
| A [Gemini API key](https://aistudio.google.com/apikey) | server | required | the assistant itself |
| [TabletUILib](https://github.com/SmoothieBrain/TabletUILib) | client | optional | confirmations, choices and lists on your tablet |
| [Vosk](https://alphacephei.com/vosk/) and its small English model | client | optional | the "Heimdall" wake word (the hand gesture works without it); admins can download it from Heimdall's tablet app |

## Who installs what

- **The server** runs Heimdall.Server and Runeworks.Server.
- **Every player** installs Heimdall.Client and Runeworks.Client, and the mod manager makes the versions match the
  server's. Only admins (the `owner` or `moderator` role in `users.json`, TavernLib) can talk to it; change the roles
  with `Roles` in MelonPreferences.cfg. Anyone else who says the name hears a short "not for you" sound, and their game
  stops listening until they join again.

## The tablet

With [TabletUILib](https://github.com/SmoothieBrain/TabletUILib) on your game, Heimdall's tablet app (its own bubble; only admins can use it) is used for:

- **Run or Cancel** on dangerous commands (any word on the `TabletWords` list: kill, kick, ban, delete and so on), so a
  misheard "kick" never happens by itself. Other commands not on the `SafeCommands` list are asked out loud ("Run time
  future 2h?") and run on a spoken yes.
- **Choices**, whenever Heimdall asks which one you mean. He asks out loud too: press one, say it, or press "none of
  these" and say it. The first answer clears the other.
- **Lists and details** it would rather show than read out.
- **Your last question and its answer**, on the home page, so a mishearing is easy to spot.

Without TabletUILib, commands that need Run are refused and choices are asked out loud.

Heimdall's own actions run at once: looking up players, places, items and the docs, teleporting, giving items (into
an empty hand, or in front of you; a stack of something that stacks comes in one pouch however many,
unless you ask for them loose, in pouches of a stack each, or in a bag), feeding and healing, saving places. A command that doesn't parse goes back to
the assistant to fix, not to your tablet. A saved `SafeCommands` in MelonPreferences.cfg stays as it was when a new
version changes the default; delete the line to get the new default.

## Tokens

Gemini's Live API bills the whole setup and conversation on every turn, with no caching, and the free tier allows
65,000 tokens a minute. So the prompt stays small (about 1,500 tokens). Items, console commands and game knowledge
are looked up when needed. Game knowledge comes from [TavernDocs](https://docs.townshiptale.dev), whose index is kept
in `UserData/Heimdall/docs`. Old turns are dropped once the history passes `HistoryTokens` twice over. A question
with one lookup costs about 2,000 to 2,500 tokens.

## Install

- **Server:** `Heimdall.Server.dll` in `Mods`, with TavernLib. Put a Gemini API key from
  [AI Studio](https://aistudio.google.com/apikey) in `UserData/Heimdall/gemini_key.txt`, or set `GEMINI_API_KEY`.
- **Admins' games:** `Heimdall.Client.dll` in `Mods`, plus TabletUILib for the tablet. For the wake word, press
  **Wake word** in Heimdall's tablet app: it downloads Vosk (56 MB, checked against known hashes) into
  `UserData/Heimdall/vosk` in the background, then asks you to restart. Or put it there yourself: `libvosk.dll` and the
  three DLLs beside it from [vosk-win64-0.3.45](https://github.com/alphacep/vosk-api/releases/tag/v0.3.45), and the
  [small English model](https://alphacephei.com/vosk/models) unpacked as `model/`. Without it, the hand still works.

## Settings

Server (`[Heimdall]` in MelonPreferences.cfg):

| Setting | Default | |
| --- | --- | --- |
| `Model` | `gemini-3.8-live` | The Gemini Live model. |
| `Voice` | `Iapetus` | The voice it answers in. |
| `Roles` | `owner, moderator` | Who may use it. |
| `SafeCommands` | teleports, feeding, time, lists | Commands, by how they start, that run without asking. |
| `TabletWords` | kill, kick, ban, delete... | Commands with any of these words always wait for Run on the tablet. |
| `Instructions` | | Anything extra to tell it, such as server rules or what places are called. |
| `GroupRadius` | `5` | "Us" and "we" mean you and everyone within this many metres, in the same area. |
| `ItemEffect` | `smoke-puff` | A Runeworks effect, played small, where a given item appears (`runeworks list` shows them); empty for none. |
| `PointAngle` | `10` | "That guy": the pointing cone's half-angle in degrees (looking uses 70% of it). |
| `PointDistance` | `60` | How far the pointing cone reaches, in metres. |
| `HistoryTokens` | `3000` | Conversation history kept, in tokens; every turn bills all of it. |
| `IdleMinutes` | `5` | How long a conversation stays open, so follow-ups like "and Bob too" work. |
| `ConfirmSeconds` | `60` | How long the tablet waits. |
| `Aliases` | | Words speech gets wrong in item and material names, as heard=meant (`vallium=valyan`). Names that sound close are fixed without it. |
| `LocalEndpoint` | | A self-hosted Ollama, such as `http://ollama:11434` (see below). Empty: Gemini does it all. |
| `LocalModel` | `qwen3:30b-a3b` | The Ollama model. |
| `LocalContext` | `24576` | Its context size in tokens (`num_ctx`). |
| `LocalKeepAlive` | `30m` | How long Ollama keeps it loaded after a request. |
| `LocalTimeout` | `120` | Seconds to wait for it. |
| `Debug` | `false` | Log every message to and from Gemini (without audio). |

Client: `WakeWord` (on), `WakeWords` (Heimdall), `WakeSpellings` (other ways it's heard), `WakeLearned` (spellings it learnt from your voice), `WakeLog` (log what the
listener hears, on your PC only, to add spellings), `On` (off), `SkyLook` (off) and `SkyAngle` (55 degrees above the horizon), `Reach` (how close to the mouth, 0.08 m), `Microphone` (empty: the voice chat one), `Volume`,
`Chimes`, `Buzz`, `TalkButton` (DoubleTap or Off), `Cue` (the rune circle over your hand, off), and `Key` for flat screen (hold to talk).

## Self-hosted model

Gemini works from a small prompt, since every turn bills all of it. With `LocalEndpoint` set, Gemini still listens
and speaks, but hands each request to a model on your own Ollama, which has everything in its context: every item,
the names players use, materials, creatures, places, console commands and your `Instructions`. It answers with the
actions to run. It's slower (several seconds a request on a CPU, more when the model has to load) and sees the whole
lists. Ollama keeps the fixed part between requests, so only the first one after a load is slow. Use the same model
and `LocalContext` as anything else on that Ollama, or they swap it in and out.

`heimdall local <player>` writes the context it gets to `UserData/Heimdall/local-context.txt`; `heimdall local
<player> <text>` hands it a request as that player, without voice.

## Console

`heimdall status`, `heimdall places`, `heimdall showplaces <player>`, `heimdall commands` (writes the command list it gets), `heimdall forget
<player>`, `heimdall debug <on>`, and for testing without a headset `heimdall ask <player> <text>` and `heimdall
ask-wav <player> <file.wav>`.

## Places

It knows the game's spawn areas, the map's landmarks, the caves by layer and the forest. Add your own by standing
there and saying "remember this spot as ...". They're kept in `UserData/Heimdall/places.json`.

The build runs on GitHub Actions against [att-stubs](https://github.com/ChatonIsHere/att-stubs), and each push to main is released as `YY.M.N`.

Icon: <a href="https://www.flaticon.com/free-icons/horn" title="horn icons">Horn icons created by Magnific - Flaticon</a>
