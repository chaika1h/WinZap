//! Invented people and chats, for pictures of WinZap to show others (the
//! `demo` feature, `build.ps1 -Demo`; docs/SCREENSHOTS.md). No WhatsApp client
//! is made, so nothing is sent or received. The archive, in a folder of its
//! own, is emptied and filled anew at each start.

use super::*;
use crate::store::{Call, Group, Message};

/// The only folder it opens in: it empties the archive it finds.
const FOLDER: &str = "WinZap-Demo";

const ME_NAME: &str = "Robin Vale";
const ME: &str = "12025550100@s.whatsapp.net";

const MIN: i64 = 60;
const HOUR: i64 = 60 * MIN;
const DAY: i64 = 24 * HOUR;

/// (their number's end, their name). 202-555-01xx is kept for fiction.
const PEOPLE: [(&str, &str); 10] = [
    ("101", "Maya Lindqvist"),
    ("102", "Theo Marlowe"),
    ("103", "Iris Okafor"),
    ("104", "Jonas Birk"),
    ("105", "Lena Castellan"),
    ("106", "Oscar Wrenfield"),
    ("107", "Nora Halvorsen"),
    ("108", "Felix Amberley"),
    ("109", "Mum"),
    ("110", "Corner Bakery"),
];

fn person(end: &str) -> String {
    format!("12025550{end}@s.whatsapp.net")
}

fn group(number: u32) -> String {
    format!("1203630000000000{number:02}@g.us")
}

macro_rules! picture {
    ($name:literal) => {
        (
            $name,
            include_bytes!(concat!("../demo/", $name, ".jpg")).as_slice(),
        )
    };
}

struct Teller<'a> {
    store: &'a Store,
    chat: String,
    count: u32,
}

impl Teller<'_> {
    /// Files a message; `from` is the end of its writer's number, empty for
    /// us. Returns its id.
    fn say(&mut self, from: &str, ts: i64, text: &str, rest: Message) -> String {
        self.count += 1;
        let id = format!("DEMO{:04}", self.count);
        let kind = if rest.kind.is_empty() {
            "text".to_owned()
        } else {
            rest.kind.clone()
        };
        let mine = from.is_empty();
        let _ = self.store.add_message(&Message {
            id: id.clone(),
            chat: self.chat.clone(),
            sender: if mine { String::new() } else { person(from) },
            from_me: mine,
            ts,
            text: text.to_owned(),
            kind,
            status: if mine { READ } else { 0 },
            ..rest
        });
        let _ = self.store.touch_chat(&self.chat, None, ts, 0);
        id
    }

    fn text(&mut self, from: &str, ts: i64, text: &str) -> String {
        self.say(from, ts, text, Message::default())
    }

    /// An answer to `to`, which `whose` wrote ("" for us).
    fn answer(&mut self, from: &str, ts: i64, text: &str, to: (&str, &str, &str)) -> String {
        let (id, whose, words) = to;
        self.say(
            from,
            ts,
            text,
            Message {
                quote_id: id.to_owned(),
                quote_sender: if whose.is_empty() {
                    ME.to_owned()
                } else {
                    person(whose)
                },
                quote_text: words.to_owned(),
                ..Message::default()
            },
        )
    }

    fn react(&self, id: &str, who: &str, emoji: &str, ts: i64) {
        let sender = if who.is_empty() {
            String::new()
        } else {
            person(who)
        };
        let _ = self.store.set_reaction(&self.chat, id, &sender, emoji, ts);
    }
}

/// A voice message's loudness: 64 bars that rise and fall as speech does.
fn waveform(seed: u32) -> Vec<u8> {
    (0..64u32)
        .map(|at| {
            let swing = (f64::from(at + seed) * 0.55).sin().abs() * 60.0;
            let grain = f64::from((at * 37 + seed * 11) % 40);
            (12.0 + swing + grain * 0.6).min(100.0) as u8
        })
        .collect()
}

impl Engine {
    /// Always in place of the connection, so true; the caller stops there.
    pub(super) fn start_demo(&mut self) -> bool {
        if self.dir.file_name().is_some_and(|name| name == FOLDER) {
            self.open_demo();
        } else {
            self.status(
                "failed",
                "This is the demo's engine, and it opens only the demo's folder.",
            );
        }
        true
    }

    pub(super) fn demo_profile(&self) {
        self.emit.emit(&Event::Profile {
            id: ME,
            name: ME_NAME,
            about: "Somewhere near the water",
            about_emoji: "",
            about_until: 0,
            username: "",
        });
    }

    fn open_demo(&mut self) {
        let folder = self.dir.join("demo");
        let _ = std::fs::create_dir_all(&folder);
        let mut files = HashMap::new();
        for (name, bytes) in [
            picture!("lake"),
            picture!("sea"),
            picture!("hills"),
            picture!("a_lake"),
            picture!("a_sea"),
            picture!("a_cup"),
            picture!("a_cat"),
            picture!("a_bike"),
            picture!("a_leaf"),
        ] {
            let path = folder.join(format!("{name}.jpg"));
            let _ = std::fs::write(&path, bytes);
            files.insert(name, path.to_string_lossy().into_owned());
        }
        if let Err(error) = self.store.clear() {
            return self.error(&format!("The demo could not be made: {error}"));
        }
        self.me = Some(ME.to_owned());
        self.fill_demo(&files);
        self.emit.emit(&Event::Me {
            id: ME.to_owned(),
            name: ME_NAME.to_owned(),
        });
        self.connected = true;
        self.status("connected", "");
        self.emit_chats();
        self.emit_calls();
    }

    fn fill_demo(&mut self, files: &HashMap<&str, String>) {
        let now = now();
        for (end, name) in PEOPLE {
            let _ = self.store.set_contact(&person(end), Some(name));
            let _ = self.store.set_avatar(&person(end), "");
        }
        let _ = self.store.set_avatar(ME, "");
        for (end, face) in [
            ("101", "a_leaf"),
            ("103", "a_cat"),
            ("105", "a_sea"),
            ("110", "a_cup"),
        ] {
            let _ = self.store.set_avatar(&person(end), &files[face]);
        }

        let photo = |name: &str, small: &[u8], caption: &str| Message {
            kind: "image".to_owned(),
            caption: caption.to_owned(),
            width: 1280,
            height: 960,
            thumb: small.to_vec(),
            media_path: files[name].clone(),
            ..Message::default()
        };
        // A second of silence, so that a voice message is there to play.
        let mut wav = b"RIFF\xa4\x3e\0\0WAVEfmt \x10\0\0\0\x01\0\x01\0\x40\x1f\0\0\x80\x3e\0\0\x02\0\x10\0data\x80\x3e\0\0".to_vec();
        wav.resize(44 + 16_000, 0);
        let silence = self.dir.join("demo").join("voice.wav");
        let _ = std::fs::write(&silence, wav);
        let silence = silence.to_string_lossy().into_owned();
        let voice = |seconds: u32, seed: u32| Message {
            kind: "audio".to_owned(),
            duration: seconds,
            file_name: "Voice message".to_owned(),
            file_size: u64::from(seconds) * 2_400,
            thumb: waveform(seed),
            media_path: silence.clone(),
            ..Message::default()
        };
        let lake = include_bytes!("../demo/lake_t.jpg").as_slice();
        let sea = include_bytes!("../demo/sea_t.jpg").as_slice();
        let hills = include_bytes!("../demo/hills_t.jpg").as_slice();

        // The group the pictures are taken of: a bit of everything, and the
        // photo near the end, where the chat opens.
        let trip = group(1);
        let trip_people = ["101", "102", "103", "104"];
        self.demo_group(&trip, "Lake weekend", &trip_people, &files["a_lake"], now);
        let list = include_bytes!("../demo/packing.pdf").as_slice();
        let list_path = self.dir.join("demo").join("Packing list.pdf");
        let _ = std::fs::write(&list_path, list);
        let t = now - 74 * MIN;
        let mut say = Teller {
            store: &self.store,
            chat: trip.clone(),
            count: 0,
        };
        say.text(
            "102",
            now - DAY - 3 * HOUR,
            "Who's still in for the weekend?",
        );
        say.text("", now - DAY - 3 * HOUR + 2 * MIN, "Me! And I can drive");
        say.text(
            "104",
            now - DAY - 3 * HOUR + 6 * MIN,
            "In. I'll bring the big tent ⛺",
        );
        say.say(
            "101",
            t,
            "📄 Packing list.pdf",
            Message {
                kind: "document".to_owned(),
                file_name: "Packing list.pdf".to_owned(),
                file_size: list.len() as u64,
                duration: 2,
                media_path: list_path.to_string_lossy().into_owned(),
                ..Message::default()
            },
        );
        self.demo_poll(&trip, "103", t + 2 * MIN);
        let mut say = Teller {
            store: &self.store,
            chat: trip.clone(),
            count: 50,
        };
        let where_to = say.text(
            "103",
            t + 4 * MIN,
            "Are we meeting there or going together?",
        );
        say.answer(
            "",
            t + 6 * MIN,
            "Together, I'll pick you all up at 8",
            (&where_to, "103", "Are we meeting there or going together?"),
        );
        let early = say.text("104", t + 7 * MIN, "8 in the *morning*? On a Saturday?");
        say.react(&early, "101", "😂", t + 8 * MIN);
        say.react(&early, "", "😂", t + 8 * MIN);
        let spoken = say.say("102", t + 11 * MIN, "🎤 Voice message", voice(23, 3));
        say.answer(
            "",
            t + 13 * MIN,
            "Good point, let's take the coast road then",
            (&spoken, "102", "🎤 Voice message"),
        );
        let view = say.say(
            "101",
            t + 18 * MIN,
            "📷 Photo",
            photo("lake", lake, "This was the view at six this morning"),
        );
        say.react(&view, "102", "😍", t + 19 * MIN);
        say.react(&view, "103", "😍", t + 19 * MIN);
        say.react(&view, "", "❤️", t + 20 * MIN);
        say.text("", t + 20 * MIN, "Can't wait! 🙌");

        // The others, for the list; each opens to a few lines of its own.
        self.demo_chat(
            &person("101"),
            &[
                (
                    "101",
                    now - 3 * HOUR,
                    "Did you see the forecast? Sun all weekend",
                ),
                ("", now - 3 * HOUR + 2 * MIN, "Finally!"),
                ("101", now - 6 * MIN, "I found the map from last year"),
                ("101", now - 5 * MIN, "Shall I bring it tonight?"),
            ],
            2,
        );
        self.demo_chat(
            &person("105"),
            &[("", now - 5 * HOUR, "How was the crossing?")],
            0,
        );
        let mut say = Teller {
            store: &self.store,
            chat: person("105"),
            count: 0,
        };
        say.count = 60;
        let calm = say.say(
            "105",
            now - 2 * HOUR,
            "📷 Photo",
            photo("sea", sea, "Calm all the way"),
        );
        say.react(&calm, "", "😮", now - 2 * HOUR + 90);
        self.demo_chat(
            &person("104"),
            &[
                ("104", now - 4 * HOUR, "Do you still have my bike pump?"),
                (
                    "",
                    now - 4 * HOUR + 9 * MIN,
                    "It's by the door, come by whenever",
                ),
            ],
            0,
        );
        let ride = group(2);
        self.demo_group(
            &ride,
            "Sunday ride",
            &["104", "106", "107", "108"],
            &files["a_bike"],
            now,
        );
        self.demo_chat(
            &ride,
            &[
                ("107", now - 9 * HOUR, "Route is up: 48 km, two climbs"),
                ("106", now - 8 * HOUR - 20 * MIN, "Two *small* climbs?"),
            ],
            0,
        );
        let mut say = Teller {
            store: &self.store,
            chat: ride.clone(),
            count: 60,
        };
        say.say(
            "108",
            now - 8 * HOUR,
            "📷 Photo",
            photo("hills", hills, "Define small"),
        );
        let _ = self.store.set_unread(&ride, 3);
        self.demo_chat(
            &person("109"),
            &[
                ("109", now - DAY - HOUR, "Dinner on Sunday?"),
                ("", now - DAY - 50 * MIN, "Of course. I'll bring dessert 🍰"),
            ],
            0,
        );
        self.demo_chat(
            &person("110"),
            &[(
                "110",
                now - DAY - 5 * HOUR,
                "Your sourdough is ready to pick up 🥖",
            )],
            0,
        );
        self.demo_chat(
            &person("102"),
            &[
                (
                    "",
                    now - 2 * DAY,
                    "The book was great, I'll return it this week",
                ),
                (
                    "102",
                    now - 2 * DAY + 5 * MIN,
                    "Keep it, I have the second one for you",
                ),
            ],
            0,
        );
        let mut say = Teller {
            store: &self.store,
            chat: person("106"),
            count: 0,
        };
        say.say("106", now - 3 * DAY, "🎤 Voice message", voice(47, 9));
        self.demo_chat(&person("106"), &[], 0);
        self.demo_chat(
            &person("103"),
            &[
                ("103", now - 4 * DAY, "She learned to open the fridge."),
                ("", now - 4 * DAY + MIN, "The cat?!"),
            ],
            0,
        );
        self.demo_chat(
            &person("108"),
            &[("", now - 5 * DAY, "Happy birthday! 🎂")],
            0,
        );

        let _ = self
            .store
            .set_groups(
                &[(&trip, "Lake weekend"), (&ride, "Sunday ride")].map(|(id, name)| Group {
                    id: id.clone(),
                    name: name.to_owned(),
                    ..Group::default()
                }),
            );
        let _ = self.store.set_pinned(&trip, now);
        let _ = self.store.set_pinned(&person("101"), now - 1);
        let _ = self.store.set_muted_until(&ride, -1);
        let _ = self.store.set_favorites(&[person("101"), person("109")]);

        for (at, (end, mine, seconds, video, result)) in [
            ("101", false, 754, true, "answered"),
            ("109", true, 1_322, false, "answered"),
            ("104", false, 0, false, "missed"),
            ("105", true, 418, true, "answered"),
            ("102", false, 96, false, "answered"),
        ]
        .into_iter()
        .enumerate()
        {
            let _ = self.store.add_call(&Call {
                id: format!("DEMOCALL{at}"),
                peer: person(end),
                from_me: mine,
                ts: now - (at as i64) * 11 * HOUR - 2 * HOUR,
                duration: seconds,
                video,
                result: result.to_owned(),
                ..Call::default()
            });
        }
    }

    fn demo_chat(&self, chat: &str, lines: &[(&str, i64, &str)], unread: u32) {
        let mut say = Teller {
            store: &self.store,
            chat: chat.to_owned(),
            count: 0,
        };
        for (from, ts, text) in lines {
            say.text(from, *ts, text);
        }
        let _ = self.store.set_unread(chat, unread);
        let _ = self.store.set_history_whole(chat);
    }

    fn demo_group(&mut self, id: &str, name: &str, people: &[&str], face: &str, now: i64) {
        let _ = self.store.touch_chat(id, Some(name), now - 30 * DAY, 0);
        let _ = self.store.set_avatar(id, face);
        let _ = self.store.set_history_whole(id);
        let _ = self.store.add_message(&Message {
            id: "DEMOSTART".to_owned(),
            chat: id.to_owned(),
            ts: now - 30 * DAY,
            text: "You created this group".to_owned(),
            kind: "system".to_owned(),
            ..Message::default()
        });
        let others: Vec<String> = people.iter().map(|end| person(end)).collect();
        self.group_sizes.insert(id.to_owned(), Some(others.len()));
        let mut members: Vec<serde_json::Value> = others
            .iter()
            .map(|id| serde_json::json!({ "id": id, "jid": id, "name": "", "admin": false, "me": false, "label": "", "saved": true, "number": "" }))
            .collect();
        members.insert(0, serde_json::json!({ "id": ME, "jid": ME, "name": ME_NAME, "admin": true, "me": true, "label": "", "saved": false, "number": "" }));
        let _ = self.store.set_chat_details(id, &serde_json::json!({
            "about": "", "username": "", "created_by": ME, "created_at": now - 30 * DAY,
            "members": members, "announce": false, "locked": false, "admin_add": false, "approval": false,
        }).to_string());
        self.group_members.insert(id.to_owned(), others);
    }

    fn demo_poll(&self, chat: &str, from: &str, ts: i64) {
        use whatsapp_rust::waproto::protobuf::MessageField;
        let mut poll = wa::message::PollCreationMessage::default();
        poll.name = Some("Dinner on Saturday?".into());
        poll.selectable_options_count = Some(1);
        for name in ["Barbecue", "Pasta by the fire"] {
            let mut option = wa::message::poll_creation_message::Option::default();
            option.option_name = Some(name.into());
            poll.options.push(option);
        }
        let mut message = wa::Message::default();
        message.poll_creation_message_v3 = MessageField::some(poll);
        let mut info = wa::MessageContextInfo::default();
        info.message_secret = Some(vec![9; 32]);
        message.message_context_info = MessageField::some(info);
        let Some(shown) = content::content(&message) else {
            return;
        };
        let text = shown.text.clone();
        let mut say = Teller {
            store: &self.store,
            chat: chat.to_owned(),
            count: 40,
        };
        let id = say.say(from, ts, &text, shown);
        for (voter, option) in [
            ("101", "Barbecue"),
            ("104", "Barbecue"),
            ("", "Barbecue"),
            ("102", "Pasta by the fire"),
        ] {
            let voter = if voter.is_empty() {
                String::new()
            } else {
                person(voter)
            };
            let _ = self
                .store
                .set_poll_vote(chat, &id, &voter, &[option.to_owned()], ts + 60);
        }
    }
}

#[cfg(test)]
mod tests {
    use std::sync::{Arc, Mutex};
    use std::time::{Duration, Instant};

    /// The whole engine started in `folder`, with the lake's chat asked for:
    /// what it told the app until `last` came.
    fn told(folder: &str, last: &str) -> Vec<serde_json::Value> {
        let root = std::env::temp_dir().join(format!("winzap-{folder}-{}", std::process::id()));
        let dir = root.join(folder);
        let (sender, receiver) = tokio::sync::mpsc::unbounded_channel();
        let events = Arc::new(Mutex::new(Vec::<serde_json::Value>::new()));
        let keep = events.clone();
        let emit = super::Emitter::new(move |json: &str| {
            keep.lock()
                .unwrap()
                .push(serde_json::from_str(json).unwrap());
        });
        let ask =
            serde_json::json!({ "cmd": "get_messages", "chat": super::group(1), "limit": 60 });
        sender.send(serde_json::from_value(ask).unwrap()).unwrap();
        let running = std::thread::spawn(move || super::run(dir, receiver, emit));
        let start = Instant::now();
        while !events
            .lock()
            .unwrap()
            .iter()
            .any(|event| event["type"] == last)
        {
            assert!(start.elapsed() < Duration::from_secs(30), "no {last}");
            std::thread::sleep(Duration::from_millis(20));
        }
        drop(sender);
        running.join().unwrap();
        let _ = std::fs::remove_dir_all(root);
        let events = events.lock().unwrap();
        events.clone()
    }

    #[test]
    fn the_demo_opens_connected_with_its_chats() {
        let events = told("WinZap-Demo", "messages");
        let of = |kind: &str| events.iter().find(|event| event["type"] == kind).unwrap();
        assert_eq!(of("status")["state"], "connected");
        let chats = of("chats")["chats"].as_array().unwrap();
        assert_eq!(chats.len(), 11);
        assert!(chats.iter().all(|chat| chat["last_ts"].as_i64() > Some(0)));
        let messages = of("messages")["messages"].as_array().unwrap();
        for kind in ["text", "image", "audio", "document", "poll", "system"] {
            assert!(
                messages.iter().any(|message| message["kind"] == kind),
                "{kind}"
            );
        }
        assert!(events.iter().all(|event| event["type"] != "error"));
    }

    #[test]
    fn the_demo_leaves_any_other_folder_alone() {
        let events = told("WinZap", "messages");
        let states: Vec<_> = events
            .iter()
            .filter(|event| event["type"] == "status")
            .collect();
        assert_eq!(states.len(), 1);
        assert_eq!(states[0]["state"], "failed");
        let messages = events
            .iter()
            .find(|event| event["type"] == "messages")
            .unwrap();
        assert!(messages["messages"].as_array().unwrap().is_empty());
    }
}
