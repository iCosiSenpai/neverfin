# Changelog

NeverFin is in development: every 0.x version is a pre-release.

## 0.12.0 (2027-01-01)

- Fixed: **the setup came back in the app** for whoever had added it from the last step and had not pressed Finish. Now it is over as soon as the last step appears, and one left halfway goes on from the same step on any device. Repeating it in one place no longer opens it in the others. After this update it does not come back to who gets messages already.
- New: **the AI is a step of the setup**, for who looks after the server. It shows what an AI adds, and every service has a guide of its own. Paste the key and NeverFin does the rest: it chooses a light model among those of the service, tries it, shows what it wrote, and moves to another one if that does not work.
- New: **guides one thing at a time**, for every channel and every AI. All the steps are in sight, only the one to do now is open, with one button that opens the right page. Coming back, the next step is open. What has to be written elsewhere is ready to copy.
- New: for Gmail and iCloud only the address and the password are left to write.
- The app has a page of its own, with only the steps for the phone or computer in use, and a picture of what to press.
- In **Server** the AI comes right after the channels. With a new key, the model you chose is tried again first.
- One offer at a time on the first page: the AI for who can set it up, then the app. Both can be refused for good.
- On a phone, connecting Telegram starts from the button that opens it. The code to scan is for another phone.
- Fixed: **a season that was in cinemas first was not recognised** when the library has it as the season after the last one, as the fourth of Kaguya-sama. The same for short sequels that the ID lists keep among the specials, as Saiki K. Reawakened or Psycho-Pass 3: First Inspector.

## 0.11.4 (2026-12-30)

- Fixed: **NeverFin did not open inside Jellyfin in Safari with the extension Wipr Extra**, and said `element.nodeName.toLowerCase`. Since the middle of December that extension changes how a page adds something to itself, and breaks at plain text. Now NeverFin only gives it what it expects. This is what had kept it on its logo in 0.11.2 and 0.11.3 too.
- Fixed: after a season was corrected, the news of the wrong anime could still arrive. Now the right one is followed, with what people had said about it.
- Fixed: a message that was corrected while it waited could arrive twice, if the season was watched again.
- Fixed: a channel set up, or removed, in **Server** did not show in **Notifications** until the page was loaded again.
- Fixed: two quick presses on a switch could leave the page saying the opposite of the server.
- Fixed: when the sign-in ended while the page was open, it said that Jellyfin did not answer. Now it asks to sign in again.
- Fixed: with an answer lost on the way, the code of Telegram stayed there after connecting, and the list of the library stopped updating. An AI that was turned off still looked in use.
- Fixed: under parental control, the title of something hidden later could still be read among the latest messages. It counts for what happens from now on.
- With the search by title turned off, opening a series that is not recognised no longer looks for its title on AniList by itself.
- A name chosen by somebody is never shown as a link. One person can no longer make the others wait, by asking for codes or titles again and again.
- On a tall phone the parts of the first setup no longer spread to fill the screen. The colored stripes beside the messages and the explanations are gone, and some English texts read better.
- [Help](docs/help.md) says what to do when the page does not open.
- Updating keeps everything.

Known limits
- Tried beside an imitation of Wipr Extra, which breaks NeverFin 0.11.3 with the very same words. The real one is only on the iPhone where it was seen.
- Other parts of Jellyfin, and other plugins, may have the same trouble with that extension.
- What was already said about [0.11.3](#0113-2026-12-27) and the versions before it still holds.

## 0.11.3 (2026-12-27)

- Fixed: inside Jellyfin **the page could still stay on its logo**, for two reasons, both outside NeverFin. Now it no longer depends on either.
  - Going in and out of the pages of Jellyfin, sometimes its web client trips over the ones it keeps, and never tells a page that it was opened. NeverFin waited for that. Now it starts as soon as it is there.
  - Jellyfin starts the script of a plugin's page from an address made on the spot (`blob:`). When the browser, or one of its extensions, refuses it, nothing starts and nobody is told. Now the page starts by itself, as most plugins do, and knows a second way when the first is closed.
- When nothing can start, the page says it at once instead of after 30 seconds: what to do, the reason the browser gives, and a link to NeverFin on its own. The card with **Try again** says the reason too. The address of your server is left out, so a photo of it can be shared.
- Fixed: on a phone, the logo above the form to sign in touched the top edge.
- Tried also with the engine of Firefox.
- Updating keeps everything.

Known limits
- It was seen on an iPhone that could not be tried here. Both reasons above gave the very same screen, but which one it was there is not known.
- When Jellyfin's web client trips over its pages, the one you leave may stay on the screen with the next one. Reloading puts it right.
- An extension that stops every script of the address stops NeverFin too. The page says so, and it has to be turned off for that address.
- What was already said about [0.11.2](#0112-2026-12-27) and the versions before it still holds.

## 0.11.2 (2026-12-27)

- Fixed: **the page could show the logo for ever**, inside Jellyfin and on its own, when one of its files was lost on the way or was an old one that the browser, or a service such as Cloudflare, had kept from the version before. Now the files of each version have an address of their own, so old and new never mix. When one does not arrive, NeverFin tries again by itself, from an address nobody has kept.
- When it really cannot open, the page says so and offers **Try again**. The same when an answer takes more than 15 seconds: if it comes in the next 15, the page opens by itself.
- Fixed: with Jellyfin under a path of its own, such as `/jellyfin`, who was not signed in never got to the form to sign in at `/NeverFin`.
- Fixed: the message after a video could be lost when one of its files was, or in a tab that was open during an update.
- Tried also with the engine of Safari.
- Updating keeps everything.

Known limits
- When a part of the page stays lost, only every other press of **Try again** loads the page anew. What was not saved is protected from the first press, not from the second.
- What was already said about [0.11.1](#0111-2026-12-27) and the versions before it still holds.

## 0.11.1 (2026-12-27)

- **Faster pages.** With the network and the processor of an average phone, your series are there after 1.2 seconds instead of 2.1 the first time, and after 0.8 instead of 1.9 the next times, with 6 KB to load instead of 45. Everything is asked for at once, the texts come down only when they change, and the example of a message is made only when somebody gets to see it.
- Searching for a title in a large library is about four times faster: one question for all the seasons instead of one for each series.
- New: in the app and in the browser, going back returns to the part, or to the step of the setup, you were in instead of leaving NeverFin.
- New: when a choice was changed and not saved yet, the page says so next to **Save**.
- Fixed: on a phone the confirmation under a button could end up behind the bar at the bottom.
- Fixed: inside Jellyfin, with a window about 1180 pixels wide, the last logo at the top went beyond the edge.
- Fixed: with more than a hundred seasons that are not clear, **Add those I finished before** never got to the older ones.
- Fixed: after a first try without an answer from Jellyfin, **Try again** left the page empty until it was loaded again.
- Fixed: **Sign out** without a network looked done while the sign-in was still open on the server. Now the page says so.
- Safer: who stops being an admin while they connect a channel reserved to admins can no longer finish, and what only an admin sees is never kept by the browser.
- Updating keeps everything.

Known limits
- Inside Jellyfin's dashboard the way back belongs to Jellyfin: going back from NeverFin leaves it, and what was not saved is lost.
- What was already said about [0.11.0](#0110-2026-12-26) and the versions before it still holds.

## 0.11.0 (2026-12-26)

- New: **always something to read from**. “Not available” and the raw words of the source are gone. When the exact chapter is not known, the message says where to start without missing anything, or how far a later season arrives. When the anime has told the whole story, it says that nothing is left to read. Seasons counted in another way by TheTVDB, and split in parts, are understood better.
- New: **series without an ID are recognised by their title**, today’s and the ones that will come. The title is trusted only when it is the very same on AniList, the year agrees and nothing else fits. AniDB IDs work too, and so do seasons that came out too recently to be in the ID lists. For this AniList receives those titles, also of what is not anime: it can be turned off in **Server → Your library**.
- New: **one app instead of two pages**. The dashboard and `/NeverFin` now open the same thing: Series, Notifications, Server (for administrators) and Help. Nobody has to go and look for their own page any more.
- New: a **guided setup** the first time, for the administrator and for everyone else: language, where to write, what to say, what was already finished. It can be skipped, and repeated from Help.
- New: an **“i”** next to the harder words says what they mean.
- New: the **language** can be chosen at the top of every page: automatic, Italiano or English.
- New: **NeverFin as an app**: the page offers it, with a code to scan and the steps for iPhone, Android and computers.
- New: the pages lie down on wide screens and stand up on phones and on screens turned on their side. On a phone, connecting ntfy shows the steps for that phone instead of a code to scan.
- New: correcting an anime no longer needs its address. Press the title of a series that was not recognised, and choose the right one from what AniList has.
- What an administrator says about one season of a series without an ID counts for its other seasons too. When the library is made again it is found by title and year.
- Changed: works that MangaBaka marks as “erotica”, such as Berserk and Goblin Slayer, are no longer treated as pornography. They are named to whoever has no parental control.
- The instructions for the AI are written in the language of the reader, and so is what the administrator reads about them.
- Ways to support the author are in the pages and in the README, never in the messages.
- Updating keeps everything. The setup opens once for everybody, also after an update: what was already connected and chosen is still there, and one press skips it.

Known limits
- An app can only be installed when Jellyfin is reached at an `https://` address. With `http://` the browser makes a shortcut. It does not work without a connection, and the notifications keep coming from the channels.
- A title shared by more than one anime of the same year, written in another way than on AniList, or without a year in the library, is not trusted: those series are listed under **Your library**, and it is enough to say once which they are.
- What was already said about [0.10.0](#0100-2026-12-25) and the versions before it still holds.

## 0.10.0 (2026-12-25)

- New: **the whole story, not only the next season**. NeverFin walks along the seasons before and after the one that ended and picks up the films, OVAs and spin-offs of each. Whoever finishes the third season hears about the spin-off of the first, both at the end of the season and later, among the news.
- New: **every choice can be changed**. Each profile shows what it means and can be the starting point of one’s own. It is now possible to choose which works to hear about (other seasons, spin-offs, side stories, everything related), which news (announced, dated, out, arrived in the library, new volume), and whether a season is finished at its last episode or only when every episode has been seen. An example next to the choices changes with them.
- New: **following series by hand**. The personal page adds with one press the seasons that were finished before NeverFin came, and looks for any anime on AniList, even one that is not out yet. **What comes next** says it at once for every series in the list.
- New: the pages are **divided into tabs** instead of one long page. The series have their cover from the library, one line for all the seasons of a story, and a filter when there are many. The page in the dashboard opens on an overview.
- New: what this library says you have already seen is no longer proposed, neither at the end of a season nor among the news. Nor are the films that only tell a season again.
- Fixed: when parental control came after a season was finished, its title was still in the list and could be in the news. Now a series that a person may not see any more is not named at all.
- The README was made again, with pictures of the real pages, and the help is in Italian too.
- Updating keeps everything: choices, channels and series stay as they were. For the series already followed, the first rounds may tell about something announced or just out that belongs to another season of the same story: before, NeverFin did not look there.

Known limits
- Whoever is under parental control cannot look for series to follow: NeverFin could not tell what they may see.
- Whoever may open only some libraries, without other limits, can look for any anime on AniList, except those for adults.
- One person can add at most 200 anime by hand. Seasons finished earlier are added a hundred at a time, and only when the library says clearly which season of the anime they are: the page names the others.
- Something already seen can still be proposed when the library does not say what it is, as with many specials.
- What was finished before this version and is no longer in the library can take the correction of another series with the same name and season.
- The walk stops six seasons away from the one that ended. Other versions of the same story, and works that are only “related”, are taken from that season alone.
- What was already said about [0.9.2](#092-2026-12-25) and the versions before it still holds.

## 0.9.2 (2026-12-25)

- New: **it follows by itself the series you finish**, so what is new about them arrives without pressing anything. It was so only for who had chosen it; now also with Recommended, the profile everybody starts from. Whatever you stop following stays that way when you finish its next season. The seasons finished before this version are not added, and a series you had stopped before updating is followed again when you finish its next season.
- New: with **Telegram** the guide takes two gestures: paste the answer of BotFather, even all of it, and press Start on the phone. The code appears by itself, and the welcome message is also the test. On a phone the button that opens Telegram now comes before the code to scan.
- New: the guide starts from the channel that is best for almost everyone, with the others one press away. With one person, ntfy also connects by itself once its server is checked.
- Fixed: choosing another person in the guide left the code of the first one working, so a chat could end up on the wrong account. Now only the code on the screen works, and the list of people says which chat is whose.
- Fixed: taking back “Not interested” now makes NeverFin follow the series again, if it was following it by itself. Before, it said so and then stayed silent.
- Fixed: pressing Start in a bot opened without the code answered that the link had expired. Now it says how to connect.
- Updating keeps everything. With Essential, or with your own choices, nothing changes.

Known limits
- The bot still has to be made by hand: Telegram only offers a shorter way through somebody else’s bot, which could read your token.
- Who connects a channel after months without one gets, at the first round, one message for each followed series that has news.
- What was already said about [0.9.1](#091-2026-12-25) and the versions before it still holds.

## 0.9.1 (2026-12-25)

- New: wherever there is something to choose, the page says **which one is best for whom, and why**: the channels, the AI services, what to be told and when. For almost everyone the channel is Telegram, because it is the only one where a tap under the message follows a series, and its news arrives too.
- Among the AI services the first one, already chosen, is now DeepSeek: the only one in the cloud that was tried for real. Who already set one up keeps it.
- Tried for real: **Telegram** with a real bot and a phone (connecting, the test, the end of a season, the buttons Already read and Not interested) and **ntfy** on a server of one’s own that asks for a login. Both worked as they were.
- Fixed: under the password of Matrix the page said that NeverFin keeps it. It does not: it signs in once.

Known limits
- If the administrator turned off the buttons of Telegram, the page still speaks of the tap under the message to who is not connected yet.
- Discord, email, Pushover, Slack and the AI services in the cloud, except DeepSeek, were tested with simulated servers or up to where an account is needed, not with real accounts.
- What was already said about [0.9.0](#090-2026-12-25) and the versions before it still holds.

## 0.9.0 (2026-12-25)

The beta. Nothing new to learn: everything NeverFin does was tried harder, and what gave way was fixed.

- Fixed: marking a very long season as watched kept a processor of the server busy for more than a minute. With 1100 episodes it took 90 seconds of processor; now it takes 12, and Jellyfin alone takes 9.
- Fixed: a mark taken back within a minute, because it was a mistake, still sent the message. A film with two versions, marked by hand, sent none.
- Fixed: with Jellyfin on **Windows**, the only time zone to choose was UTC.
- Fixed: moving with the keyboard, what was selected could be hidden under Jellyfin’s bar, or under the end of the message in the browser.
- Fixed: on a very narrow screen, or with the page much enlarged, the list of channels went beyond the edge.
- Security: a person under parental control could be told the title of something hidden from them, if they knew its ID. An account could fill the memory of the server. A strange number written on MangaUpdates could stop the news of the followed series for everybody. A hostile mail server could keep Jellyfin busy: NeverFin no longer uses NTLM and SCRAM to sign in, so a server that accepts nothing else stops working.
- New: [the most common problems, and what to do](https://github.com/iCosiSenpai/neverfin/blob/main/docs/help.md), and forms to report a wrong season or something that does not work.
- Updating keeps everything, also directly from 0.3.0.

Known limits
- NeverFin’s own tests now run on Windows too, but it was not tried in a real Jellyfin on Windows. There, the list of time zones has one place for each country and time: choose one with the same time as yours.
- Telegram, Discord, email, Pushover, Slack and the AI services in the cloud, except DeepSeek, were tested with simulated servers or up to where an account is needed, not with real accounts.
- What was already said about [0.8.0](#080-2026-12-25) and the versions before it still holds.

## 0.8.0 (2026-12-25)

The whole message inside Jellyfin, and nothing unclear left in the dark.

- New: **the whole message in the browser**, a few seconds after the last episode, with its links and the buttons Follow, Already read and Not interested. It needs [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation), a free plugin made by others: the plugin’s page says how to install it. Without it, and in the apps and on televisions, the line on the screen stays as it was.
- New: **a line in the description of a season** says where to continue reading, in every app that shows that description. It is off until you turn it on. NeverFin adds it while the page is being shown and writes nothing in Jellyfin’s database: turn it off, or uninstall the plugin, and it is gone. When you edit a season you see it there too, but it is not saved; what you write around it is.
- New: under **Try and correct**, the list of everything you corrected. In “What happened”, a season that was not clear has a button that takes you straight to it. The page now shows where NeverFin stops before you correct it, points at the field that is wrong, and refuses a number past the end, when it knows how long the work is, or one it could not use.
- New: when your library stops one, two or three episodes before AniList, and the season began more than a year ago, the message arrives and says that it is **to be confirmed**. Until now NeverFin said nothing. If the real end arrives later, that is told too.
- Fixed: the first parts of Fate/stay night: Unlimited Blade Works and Mushoku Tensei II were taken for unfinished, because AniList also counts an episode 0.
- Fixed: whoever was in front of the screen could wait up to a minute or so for the line, while the messages of other people were waiting for an AI.
- Fixed: the word “false” above the preview in **Try and correct**.
- Updating from 0.7.0 keeps everything.

Known limits
- File Transformation has a version for each version of Jellyfin. If it is not in the catalog for yours, the browser shows the line.
- The whole message was tested in Chromium with Jellyfin Web, also together with JavaScript Injector, Plugin Pages and Custom Tabs. It was not tested in the apps or on televisions: they are expected to show the line. A page that was already open before the update has to be reloaded.
- The first time anybody opens a season, its line may not be there yet: NeverFin looks for it meanwhile and does not keep the page waiting.
- Programs that read Jellyfin with an API key never get the line. A program that signs in as a person does.

## 0.7.0 (2026-12-25)

If you want, an AI writes the first lines. The facts stay NeverFin's.

- New: **texts written by an AI**, optional and off until you set it up. A few lines above the facts on the phone, and the line on the screen.
- New: a guide for each service: **Claude, OpenAI, DeepSeek, OpenCode, Ollama** at home or in the cloud, and anything compatible with OpenAI or Claude. The models come from the service, or you write the name. A model is used only after it has written an example that passes the check.
- New: **every text is checked**. The AI is not told the numbers: it leaves a gap, and NeverFin fills it. An invented number, title or link, or a number away from its word, and the usual message leaves instead. It hears about one book and one thing to watch at most, so it cannot mix up their numbers.
- New: the text is prepared while the last episode plays and used again for everyone who finishes the same season. When messages have to leave, NeverFin waits for the texts for 45 seconds at most in each round. Several stories together never become more notifications because of these texts.
- New: the tone, your own instructions, a limit of requests per day (30 at the beginning), and everything the AI is told, in plain sight in the page.
- Nothing changes if you do not turn it on. Those who chose Essential, or "few lines", never get these texts. News and missing episodes always use NeverFin's own words, and so does a message that would not fit any more in a service with little room, such as Pushover.
- Updating from 0.6.0 keeps everything.

Known limits
- DeepSeek was tested with a real account. Claude, OpenAI, OpenCode, Ollama's cloud and the compatible ones were tested with a simulated server only. Ollama at home was tested for real, but only with very small models on a server without a graphics card: Gemma 3 1B and Qwen 2.5 1.5B took about four minutes each and wrote nothing that passed the check, so NeverFin did not accept them. No model at home has passed it yet: expect to need a bigger one, and a computer that can run it.
- The check knows numbers, titles, links and many of the ways to put a number in the wrong place, not the meaning of every sentence. A model can still put a right number in a wrong sentence or say something untrue in plain words, and more so a service that means to; a title of one word at the beginning of a sentence looks like any other word. In the messages NeverFin's facts are always right below. On the screen there is only the line.
- With a slow model the line on the screen may be NeverFin's own: it does not wait for its text. It can come up to a minute or so late when someone else's messages are waiting for theirs, and who finishes meanwhile can wait for two rounds.

## 0.6.0 (2026-12-24)

Follow a series, and hear about it only when something really changes.

- New: **follow a series**. NeverFin writes to you when a sequel or a film is announced, gets a date, comes out or arrives in your library, and when a new volume of the book comes out in its home country. Each thing once: data that disappears and comes back, or a service that does not answer, is never news.
- New: **buttons on Telegram** under every message: Follow, Already read, Not interested. The bot now listens all the time; if another program uses the same bot, switch the buttons off under More settings.
- New: **Your series** on the personal page, with the same choices. A choice is about the whole story, whatever season you make it on. For the other channels the administrator can add a link to that page under the messages.
- New: **missing episodes**. If your library does not have the last episodes of a season, or some in the middle, the message says which ones, according to AniList.
- New: "Something new about a series you follow" among the choices, with its own channel. Everything follows every series you finish; with "I choose" you decide.
- New: the task "News about the series people follow" among Jellyfin's scheduled tasks, every six hours. Series on air are looked at about once a day, finished ones about every two weeks.
- Changed: nothing is sent any more to an account that was disabled in Jellyfin.
- Fixed: a flood of long messages to the bot could keep it from hearing anybody for a day.
- Updating from 0.5.0 keeps everything. Series finished before this version are not in the list: finish or mark a season again to see it there.

Known limits
- A date with only the year is not told. AniList and MangaUpdates are written by volunteers: an announcement may arrive late, or change.
- The buttons, like the rest of Telegram, were tested with a simulated server, not yet with a real bot.
- Missing episodes are named only when it is certain how your library numbers them. If only the last one, two or three seem to be missing, NeverFin says nothing: AniList may be counting recaps or an episode 0 that your library keeps among the specials.
- What you say with a button is about everything AniList links as one story, so it can reach further than you expect: for example, from Boruto to Naruto.
- What cannot be delivered for three days is given up, news included. It stays in "What happened".
- Tested on Jellyfin 12.0 and 12.4 (Docker, Linux).

## 0.5.0 (2026-12-24)

Everyone decides what to be told, where and when.

- New: **what to tell you**, on the personal page. Three ready profiles, Essential, Recommended and Everything, or "I choose": where to continue reading, what to watch and "there is nothing else", each on all channels, on one or nowhere, with all the details or in a few lines.
- New: **when**. At once, or all together once a day or once a week, at the time you choose.
- New: **quiet hours**, a limit of messages in a day and the time zone. What waits is not lost: it arrives together afterwards.
- New, for administrators: the starting choices of those who have not chosen yet, and for each channel whether people can connect it from their own page.
- New: channel, language and parental control count as they are when a message leaves. Change them while something waits, and it follows.
- Fixed: a message the service refuses no longer takes others with it, and one that cannot leave is given up three days after its first failure, not after it was written.
- New: when an administrator corrects a season, the messages about it that are still waiting are corrected too.
- Changed: when a story ends and nothing comes after it, NeverFin no longer writes, unless you choose Everything. The page still lists it under "What happened".
- Updating from 0.4.0 keeps everything: people start from Recommended, at once.

Known limits
- The line on the screen ignores quiet hours, because whoever just finished an episode is awake.
- The limits of 0.4.0 are still there.
- Tested on Jellyfin 12.0 and 12.4 (Docker, Linux).

## 0.4.0 (2026-12-24)

Six more ways to receive the messages, each with its own guide.

- New: **Gotify**, on your own server.
- New: **Pushover**.
- New: **Matrix**. NeverFin has its own account and opens a room with each person; its password is used once and not saved. When someone disconnects, NeverFin leaves the room.
- New: **Slack**, in a channel where you may add apps.
- New: **Apprise**, for more than a hundred other services. It runs in its own container: a [compose file](docs/apprise/compose.yml) is ready, with a password so that nobody else in your network can use it. Only an administrator writes the addresses, because they can point anywhere.
- New: **Webhook**, for your own programs, such as Home Assistant or n8n: you choose the address, the method, the headers and the body.
- Changed: the guide shows the four easiest channels first; the others are under "More channels".
- Fixed: when a server behind a proxy was off for a while, ntfy messages could be thrown away instead of waiting. Now they are tried again for three days.
- Fixed: addresses without `https://` written by others in a public site can no longer turn into links in a message.

Known limits
- **Pushover and Slack were tested only up to the point where an account is needed**, as Telegram, Discord and email were. Gotify, Matrix (Synapse) and Apprise were tested with their real servers. If something does not work, please open an issue.
- The rooms on Matrix are not end-to-end encrypted.
- In a webhook, keys go in the headers: the body stays visible to the administrators.
- Apprise does not say who received a message when one of several recipients refused it: use one recipient for each address.
- The other limits of 0.3.0 are still there.
- Tested on Jellyfin 12.0 and 12.4 (Docker, Linux).

## 0.3.0 (2026-12-24)

Everyone decides where their own messages arrive.

- New: a personal page for every Jellyfin user, at your server's address followed by `/NeverFin`. It works well on a phone: people sign in with their Jellyfin account or with Quick Connect, connect their channels, send themselves a test, choose the language, see what they were sent and can remove everything.
- New: three more channels, each with its own guide.
  - **ntfy**, on ntfy.sh or on your own server, with or without a login.
  - **Discord**, in a channel where you may add webhooks.
  - **Email**, through the mail provider you already have. A code sent to the address proves that it is yours.
- New: "Try and correct" in the plugin's page. Look up a season, see the message NeverFin would send, and if something is wrong say which anime or book it is, or at which chapter it ends.
- Changed: several people can connect at the same time, and each channel stands on its own: if one is down, the others still arrive.
- Updating from 0.2.0 keeps the bot, the linked phones and the messages that were waiting.

Known limits
- **Telegram, Discord and email were tested without real accounts**: Telegram with a simulated server, email with a test mail server, Discord only up to the point where a webhook is needed. ntfy was tested with ntfy.sh. If something does not work, please open an issue.
- ntfy opens with the code or the link only on Android. On iPhone the topic and the server are written by hand.
- The settings are still few: which events, quiet hours and summaries come with 0.5.0.
- The limits of 0.2.0 about seasons marked by hand, titles that are not recognised and the short line on the screen are still there.
- Tested on Jellyfin 12.0 and 12.4 (Docker, Linux).

## 0.2.0 (2026-12-24)

The first complete loop: finish an anime season and a message on Telegram tells you where the story continues.

- New: when someone finishes a season or an anime film, NeverFin finds the manga, manhwa or light novel it comes from and says which chapter and volume to continue from, how many chapters are left, when two sources agree on it, and whether the work is complete. It also lists sequels, films and spin-offs, and marks what is already in the library.
- New: Telegram. A guide in the plugin's page takes you from no bot to the first message received: it checks every step, explains every error and picks up where you left off.
- New: one short line on the screen that played the last episode, in the apps that can show it.
- New: the page tells what was sent, what is waiting and why something was not sent.
- When NeverFin is not sure, it says so: if the sources count the seasons differently, you read "to be confirmed" and MangaUpdates' own words instead of a chapter.
- One message per person and season, even after a restart. Marking many seasons as watched at once sends nothing. Without a connection, messages wait for up to three days.
- Parental control is respected, and works for adults are left out.

Known limits
- **Telegram was tested with a simulated server, not with the real one yet.** If something does not work, please open an issue.
- An administrator links the phones, one per user. A page for every user comes with 0.3.0, together with ntfy, Discord and email.
- A wrong match cannot be corrected by hand yet.
- Seasons marked as watched by hand are handled after one quiet minute: if Jellyfin restarts in that minute, they are not noticed.
- Not recognised: series without an AniList, TheTVDB or TMDB ID, and very long shows that AniList keeps as a single entry, such as One Piece.
- Jellyfin's web app shows the short line for about three seconds and without a title. Other apps were not tested.
- If the connection breaks just while Telegram is accepting a message, that message can arrive twice.
- Tested on Jellyfin 12.0 and 12.4 (Docker, Linux).

## 0.1.0 (2026-12-23)

First version. It loads on Jellyfin 12 and checks your library; it does not send notifications yet.

- New: a page in the dashboard, under Plugins, that tells how many of your series have an AniList, TheTVDB or TMDB ID, which NeverFin will need, and which ones do not.
- New: English and Italian.

Known limits
- No notifications yet: Telegram comes with 0.2.0.
- Tested on Jellyfin 12.0 and 12.4 (Docker, Linux).
