//! Voice calls, as WhatsApp's: with one person, or a group's (all its
//! members or those picked) and a few people. A call rings here (the app
//! shows its window) and is answered or declined; one is made from a chat
//! or the Calls page; while it lasts its state (and a group call's people,
//! ringing, in it or gone) goes to the window, which mutes or ends it, adds
//! people or rings one again. Each ends up in the Calls list. A video call
//! shows their picture, or each of a group's (see `call_video`), and sends
//! ours while our camera is on (`call_camera`); a voice call can become one
//! (`call_upgrade`).

use std::collections::{HashMap, HashSet, VecDeque};
use std::sync::atomic::{AtomicI32, AtomicU8, Ordering};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Duration, Instant};

use serde::Serialize;
use tokio::sync::mpsc;
use whatsapp_rust::types::call::{
    CallAction, CallEndedElsewhere, ElsewhereOutcome, IncomingCall, VideoState,
};
use whatsapp_rust::voip::{
    CallEvent, CallHandle, CallLinkMedia, ScreenShareState, VideoUpgradeToken,
};
use whatsapp_rust::wacore::proto_helpers::MessageExt;
use whatsapp_rust::wacore::voip_control::{CallPhase, MediaSilenceReason};
use whatsapp_rust::waproto::whatsapp as wa;
use whatsapp_rust::{Client, Jid, Server};

use super::call_audio::{self, Devices, FineTimer, Wanted};
use super::call_health::Why;
use super::call_record::Asked;
use super::call_talk::{Speaking, Talk};
use super::call_upgrade::{Answer, Upgrade};
use super::call_video::{Sight, Sights, camera_on};
use super::group_sound::{self, Mute};
use super::{Engine, Event, Input, now};
use crate::store::{Call, CallWith, Message};

/// Us, among a call's people.
pub(super) const ME: &str = "me";

/// How long a call we make rings before it is given up, as WhatsApp's.
const RING_FOR: Duration = Duration::from_secs(60);
/// How much longer one that is being connected by then is given.
const CONNECTS_WITHIN: Duration = Duration::from_secs(20);
/// Safety limit for an incoming call ringing here if a terminate packet is lost.
const INCOMING_RING_FOR: Duration = Duration::from_secs(65);
/// How long into a call the microphone may stay silent before the user
/// is told Windows may be keeping it from WinZap.
const SILENCE_CHECK: Duration = Duration::from_secs(4);
/// What one of a group said of our picture holds for this long.
const REPORT_HOLDS: Duration = Duration::from_secs(5);
/// Minimum interval between repeated audio-health notices in one call.
const NOTICE_COOLDOWN: Duration = Duration::from_secs(15);

/// Gives a call its sound (`audio`), and its picture when it has one
/// (`sight`). A video call's sound is MLow, WhatsApp's own codec: the answer
/// to one doesn't say which one we took, so their phone goes on with MLow,
/// and neither side would hear the other with Opus. Should they send Opus all
/// the same, it is heard. A group's is decoded and encoded here
/// (`group_sound`), one person's by the library; one we answer (`$answer`) is
/// in MLow with or without a picture.
macro_rules! with_sound {
    ($call:expr, $answer:expr, $audio:ident, $sight:ident, $group:expr, $mute:expr, $sound:ident) => {{
        let call = $call;
        let video = $sight.get();
        let call = if $group {
            let (format, ours, theirs) = group_sound::ends(
                $audio.mic,
                $audio.speaker,
                $answer || video.is_some(),
                $mute.clone(),
                $sound.talk.clone(),
            );
            call.encoded_audio(format, ours, theirs)
        } else if video.is_some() {
            call.audio($audio.mic, $audio.speaker)
        } else {
            call.audio_opus($audio.mic, $audio.speaker)
        };
        match video {
            Some(sight) => call.video(sight.camera.clone(), sight.screen.clone()),
            None => call,
        }
    }};
}

/// One of a group call's people, as the server last had them.
#[derive(Default)]
struct Seat {
    /// The server's word for it.
    state: String,
    /// They are out of it, or don't answer, for as long as that is the word.
    out: bool,
    /// They said no.
    declined: bool,
    /// Till when they are taken to ring.
    rings_till: Option<Instant>,
    /// Since when that is the server's word.
    since: Option<Instant>,
}

impl Seat {
    /// How they are now that the server says `state`. Its words aren't all
    /// known: whoever was in it and isn't any more has left, whatever the word.
    /// One whose phone rings is `receipt`, and `invited` again when it stops:
    /// long before it would have by itself, they said no.
    fn now(&mut self, state: &str) -> &'static str {
        let out = match state {
            "connected" => false,
            "disconnected" | "rejected" | "declined" | "terminated" | "timedout" | "timeout"
            | "busy" | "unavailable" | "cancelled" | "left" => true,
            _ if state == self.state => self.out,
            "invited" => matches!(self.state.as_str(), "connected" | "receipt"),
            _ => self.state == "connected",
        };
        if state != self.state {
            let soon = self
                .since
                .is_some_and(|since| since.elapsed() < RING_FOR / 2);
            let stopped = self.state == "receipt" && state == "invited";
            self.since = Some(Instant::now());
            state.clone_into(&mut self.state);
            self.rings_till = None;
            self.declined = matches!(state, "rejected" | "declined") || (stopped && soon);
        }
        self.out = out;
        self.is()
    }

    fn is(&self) -> &'static str {
        let rings = |till: Instant| till > Instant::now();
        match (self.state.as_str(), self.out) {
            ("connected", _) => "connected",
            (_, true) if !self.rings_till.is_some_and(rings) => {
                if self.declined {
                    "declined"
                } else {
                    "left"
                }
            }
            _ => "ringing",
        }
    }
}

/// The calls ringing here, and the one under way.
#[derive(Default)]
pub(super) struct Calls {
    ringing: HashMap<String, Ringing>,
    /// Recently resolved calls, and when each was over by the server's time,
    /// so late offers cannot re-ring and late missed notices cannot overwrite
    /// an already-answered call.
    ended: HashMap<String, i64>,
    ended_order: VecDeque<String>,
    /// The server's time as an offer last told it, and when that was here:
    /// this PC's clock may be minutes off it.
    clock: Option<(i64, Instant)>,
    /// What the latest offers said of their calls, newest last: what comes
    /// of a group's later names only the call itself.
    offered: VecDeque<(String, Offered)>,
    pub(super) current: Option<Current>,
    /// Counts the calls: a late result for one that's over is dropped.
    generation: u64,
}

impl Calls {
    pub(super) fn remember_ended(&mut self, call_id: &str) {
        if call_id.is_empty() {
            return;
        }
        let over = self.server_now();
        if let Some(before) = self.ended.get_mut(call_id) {
            *before = over.max(*before);
            return;
        }
        self.ended.insert(call_id.to_owned(), over);
        self.ended_order.push_back(call_id.to_owned());
        while self.ended_order.len() > 64 {
            if let Some(oldest) = self.ended_order.pop_front() {
                self.ended.remove(&oldest);
            }
        }
    }

    pub(super) fn was_ended(&self, call_id: &str) -> bool {
        self.ended.contains_key(call_id)
    }

    fn server_now(&self) -> i64 {
        self.clock
            .map_or_else(now, |(told, since)| told + since.elapsed().as_secs() as i64)
    }

    /// An offer made at `ts` came just now, unless it is an old one again.
    fn told_time(&mut self, ts: i64) {
        if self.clock.is_none() || ts > self.server_now() {
            self.clock = Some((ts, Instant::now()));
        }
    }

    /// Whether an offer made at `ts` is of a call that is over for us. The
    /// people in a group's call can ring whoever declined or left it again,
    /// under the same id: that offer is newer than when it was over. A
    /// person's call has another id each time.
    fn is_over(&self, call_id: &str, ts: Option<i64>, group: bool) -> bool {
        self.ended
            .get(call_id)
            .is_some_and(|over| !group || ts.is_none_or(|ts| ts <= *over))
    }

    /// The first word of a call stays, but for whose it is: one that names
    /// its group knows better.
    pub(super) fn remember_offered(&mut self, call_id: &str, offered: Offered) {
        if let Some((_, known)) = self.offered.iter_mut().find(|(id, _)| id == call_id) {
            if known.peer == known.caller {
                known.peer = offered.peer;
                known.video |= offered.video;
            }
            return;
        }
        self.offered.push_back((call_id.to_owned(), offered));
        if self.offered.len() > 64 {
            self.offered.pop_front();
        }
    }

    pub(super) fn offered(&self, call_id: &str) -> Option<&Offered> {
        self.offered
            .iter()
            .find(|(id, _)| id == call_id)
            .map(|(_, offered)| offered)
    }

    /// Who called, for a call offered to this device a while ago or less.
    pub(super) fn offered_by(&self, call_id: &str) -> Option<&str> {
        self.offered(call_id)
            .map(|offered| offered.caller.as_str())
            .filter(|caller| !caller.is_empty())
    }
}

/// Where a call goes and what it was: the chat it is in, who called, when.
#[derive(Clone, Debug, PartialEq)]
pub(super) struct Offered {
    pub peer: String,
    pub caller: String,
    pub from_me: bool,
    pub video: bool,
    pub ts: i64,
}

/// An offer ringing here: what answering or declining it needs.
struct Ringing {
    call: Box<IncomingCall>,
    /// The person calling, or the group a group call is in.
    peer: String,
    video: bool,
    ts: i64,
    group: bool,
    /// Who calls (a group call's caller is not its `peer`).
    caller: String,
}

/// The call under way (one at a time).
pub(super) struct Current {
    /// Its id; a call we make has one once its offer went out.
    pub(super) id: String,
    pub(super) generation: u64,
    peer: String,
    from_me: bool,
    /// Made with video, or a video call since.
    pub(super) video: bool,
    ts: i64,
    pub(super) handle: Option<CallHandle>,
    pub(super) state: &'static str,
    /// When it was answered, for its timer and length.
    answered: Option<i64>,
    muted: bool,
    /// The same, for a group's sound.
    mute: Arc<Mute>,
    /// The other side's picture, by its number; 0 when there is none to show
    /// (their camera is off).
    picture: u32,
    /// The same of a group's people (by chat id): of those who show.
    pictures: HashMap<String, u32>,
    /// Those of them who said their camera is off: what still comes of them
    /// isn't shown.
    dark: HashSet<String>,
    /// Whether a group's call is one with video, as its people have it.
    pub(super) with_video: Option<bool>,
    /// A video call's pictures, theirs and ours.
    pub(super) sight: Sights,
    /// Whether it has video, or one of the two asks for it.
    pub(super) upgrade: Upgrade,
    /// Why a video call doesn't go well (see `call_health`); empty when it does.
    weak: &'static str,
    /// Whether our own hand is raised in a group call.
    hand_raised: bool,
    /// Participants whose hand is currently raised (by chat id).
    raised_hands: HashSet<String>,
    seats: HashMap<String, Seat>,
    /// Those of the others who turned their microphone off (by chat id).
    silent: HashSet<String>,
    /// Those of the others whose picture is their screen (by chat id).
    sharing: HashSet<String>,
    /// Why it ended, when the other side said (declined, say).
    reason: Option<&'static str>,
    /// The other side hung up.
    hung_up: bool,
    /// The microphone and speaker, once open; other ones asked for before.
    devices: Option<Arc<Mutex<Devices>>>,
    switch_to: Option<(Wanted, Wanted)>,
    /// A call link's call (`peer` is its address): nobody to ring, and not
    /// kept in the Calls list.
    pub(super) link: bool,
    /// A group call (`peer` the group, or the person who called a few, or
    /// whose call somebody was added to): its people, as last known, and
    /// their state in it.
    pub(super) group: bool,
    people: Vec<(String, &'static str)>,
    /// Everyone who was ever asked into it, for the Calls list.
    asked: Asked,
    /// Who called, for a call taken here (a group call's caller is not its `peer`).
    caller: String,
    _timer: FineTimer,
}

impl Current {
    /// One that begins, with nothing known of it yet; a video call when it
    /// has pictures.
    fn new(generation: u64, peer: &str, sight: Sights) -> Self {
        let video = sight.get().is_some();
        Self {
            id: String::new(),
            generation,
            peer: peer.to_owned(),
            from_me: false,
            video,
            ts: now(),
            handle: None,
            state: "",
            answered: None,
            muted: false,
            mute: Arc::default(),
            picture: 0,
            pictures: HashMap::new(),
            dark: HashSet::new(),
            with_video: None,
            sight,
            upgrade: Upgrade::from_the_start(video),
            weak: "",
            hand_raised: false,
            raised_hands: HashSet::new(),
            seats: HashMap::new(),
            silent: HashSet::new(),
            sharing: HashSet::new(),
            reason: None,
            hung_up: false,
            devices: None,
            switch_to: None,
            link: false,
            group: false,
            people: Vec::new(),
            asked: Asked::default(),
            caller: String::new(),
            _timer: FineTimer::start(),
        }
    }

    /// Which of their pictures may stand still: a screen's does while nothing
    /// happens on it.
    fn screens_stand_still(&self) {
        let Some(sight) = self.sight.get() else {
            return;
        };
        let theirs = self.sharing.iter().filter_map(|id| self.pictures.get(id));
        let its = Some(&self.picture).filter(|_| !self.sharing.is_empty());
        let still = theirs.chain(its).copied().filter(|number| *number != 0);
        sight.screen.may_stand_still(still.collect());
    }

    /// Nobody of a group is seen any more: it is a voice call.
    pub(super) fn all_unseen(&mut self) {
        self.sharing.clear();
        self.dark.clear();
        let shown = std::mem::take(&mut self.pictures);
        if let Some(sight) = self.sight.get() {
            shown
                .values()
                .for_each(|number| sight.screen.has_left(*number));
        }
        self.screens_stand_still();
    }

    /// How many of the others are in a group's call.
    pub(super) fn connected(&self) -> usize {
        let is_in = |(_, state): &&(String, &str)| *state == "connected";
        self.people.iter().filter(is_in).count()
    }

    /// Says when somebody who rings from now on did so long enough.
    fn over_after_ringing(&self, person: &str, inputs: &mpsc::UnboundedSender<Input>) {
        let (inputs, person) = (inputs.clone(), person.to_owned());
        let generation = self.generation;
        tokio::spawn(async move {
            tokio::time::sleep(RING_FOR + Duration::from_millis(200)).await;
            let _ = inputs.send(Input::Call(CallInput::Rung {
                generation,
                person,
                rings: false,
            }));
        });
    }

    /// Somebody came into a group's call under way: what the others were told
    /// of our microphone, camera and screen, nobody tells them.
    fn tell_newcomer(&self, client: Option<Arc<Client>>, inputs: &mpsc::UnboundedSender<Input>) {
        if self.muted {
            self.tell_muted(inputs);
        }
        let (Some(sight), Some(handle), Some(client)) =
            (self.sight.get().cloned(), self.handle.clone(), client)
        else {
            return;
        };
        if self.upgrade.is_video() {
            tokio::spawn(async move { sight.camera.tell_again(&handle, &client).await });
        }
    }

    /// Tells the others whether our microphone is off, as `muted` has it.
    fn tell_muted(&self, inputs: &mpsc::UnboundedSender<Input>) {
        let Some(handle) = self.handle.clone() else {
            // Nobody sees it yet: said once the call has begun.
            self.mute.told(|| self.muted);
            return;
        };
        let (mute, inputs, generation) = (self.mute.clone(), inputs.clone(), self.generation);
        tokio::spawn(async move {
            let told = mute.settle(|muted| handle.set_muted(muted), || handle.is_muted());
            if let Some(muted) = told.await {
                let _ = inputs.send(Input::Call(CallInput::MuteStays { generation, muted }));
            }
        });
    }
}

/// A call's state, as the window shows it.
#[derive(Debug, Serialize)]
pub(super) struct CallState<'a> {
    pub id: &'a str,
    pub peer: &'a str,
    pub name: String,
    pub from_me: bool,
    pub video: bool,
    /// `calling`, `ringing`, `connecting`, `active` or `ended`.
    pub state: &'a str,
    /// When it was answered (seconds); 0 before.
    pub answered: i64,
    pub muted: bool,
    /// The other side turned their microphone off (a group's people say so
    /// each in `participants`).
    pub they_muted: bool,
    /// The other side's picture is their screen (a group's people say so each
    /// in `participants`).
    pub they_share: bool,
    /// The other side's picture, to draw (`wz_call_frame`'s number); 0 for
    /// none. A group's people have one each in `participants`.
    pub picture: u32,
    /// Who asks for the voice call to be a video call: `ours`, `theirs` or
    /// nobody.
    pub asks: &'a str,
    /// Why a video call's picture is poor: `ours` (our connection),
    /// `between`, `theirs` or `computer`; empty while it is fine.
    pub weak: &'a str,
    pub hand_raised: bool,
    pub link: bool,
    /// Once ended: `ended`, `declined`, `unanswered`, `cancelled`,
    /// `missed`, `elsewhere`, `lost` or `failed`.
    pub reason: &'a str,
    /// Why it failed, in words, when it did.
    pub detail: &'a str,
    pub group: bool,
    /// A group call's other people: `ringing`, `connected` or `left`.
    pub participants: Vec<CallPerson>,
}

/// One of a group call's people, as the window shows them.
#[derive(Debug, Serialize)]
pub(super) struct CallPerson {
    pub id: String,
    pub name: String,
    pub state: &'static str,
    pub hand_raised: bool,
    pub muted: bool,
    /// Their picture is their screen.
    pub shares: bool,
    /// Their picture's number, as the call's own; 0 while there is none.
    pub picture: u32,
}

/// One person waiting in a call-link waiting room.
#[derive(Debug, Serialize)]
pub(super) struct WaitingPerson {
    pub id: String,
    pub jid: String,
    pub name: String,
    pub state: String,
}

/// Who a call we make is to.
enum Target {
    Person(Jid),
    /// A group's call: its members (`members` empty) or those picked.
    Group {
        group: Jid,
        members: Vec<Jid>,
    },
}

/// What a call's tasks tell the engine.
pub(super) enum CallInput {
    /// A call's offer, before the library makes anything of it.
    Offer(Box<IncomingCall>),
    /// The call is set up (an offer sent, or an answer), or couldn't be.
    Started {
        generation: u64,
        handle: Result<CallHandle, String>,
        devices: Option<Box<Devices>>,
    },
    /// The picture of the other side, or of one of a group, shows now (its
    /// number), or no longer does (0).
    Picture {
        generation: u64,
        of: Option<Jid>,
        number: u32,
    },
    /// Whether a group's call has video: its people can turn it into one
    /// that does, or no longer does.
    WithVideo { generation: u64, video: bool },
    /// Our camera's picture can't be sent.
    CameraFailed { generation: u64 },
    /// The other side's word on its camera; the token when it asks for video.
    TheirVideo {
        generation: u64,
        from: Jid,
        state: VideoState,
        token: Option<VideoUpgradeToken>,
    },
    /// What came of asking for video, or of taking theirs up.
    VideoAnswered { generation: u64, answer: Answer },
    /// A video call doesn't go well, and why; empty when it does again.
    Weak { generation: u64, why: &'static str },
    Phase {
        generation: u64,
        phase: &'static str,
    },
    /// The call's media ended, with what went wrong if something did.
    Ended {
        generation: u64,
        trouble: Option<String>,
    },
    /// A call we made rang out.
    /// It rang long enough; `late`, and longer for one being connected.
    RangOut { generation: u64, late: bool },
    /// One of a group's people is rung again (`rings`), or rang long enough.
    Rung {
        generation: u64,
        person: String,
        rings: bool,
    },
    /// The microphone or the speaker it goes through is gone.
    DeviceGone {
        generation: u64,
        mic: bool,
        speaker: bool,
    },
    /// An audio/lobby health notice (`mic_silent`, `audio_silent`, `audio_stalled`, `waiting_room_failed`).
    Notice {
        generation: u64,
        notice: &'static str,
    },
    /// Live loudness levels (0..=100) for microphone and speaker.
    Levels {
        generation: u64,
        mic: u8,
        speaker: u8,
    },
    /// Who speaks now.
    Speaking { generation: u64, who: Speaking },
    /// A participant reacted with an emoji in a group call.
    Reaction {
        generation: u64,
        participant: Jid,
        emoji: Option<String>,
        removed: bool,
    },
    /// A participant raised or lowered their hand.
    HandRaised {
        generation: u64,
        participant: Jid,
        raised: bool,
    },
    /// The others couldn't be told of our microphone: it stays as it was.
    MuteStays { generation: u64, muted: bool },
    /// One of the others turned their microphone off, or on again.
    TheirMute {
        generation: u64,
        participant: Jid,
        muted: bool,
    },
    /// One of the others shares their screen, or no longer.
    TheirScreen {
        generation: u64,
        participant: Jid,
        shares: bool,
    },
    /// A call-link waiting-room snapshot arrived.
    WaitingRoom {
        generation: u64,
        enabled: bool,
        is_admin: bool,
        users: Vec<(Jid, String)>,
    },
    /// A group call's people changed: each one's id and state in it.
    Roster {
        generation: u64,
        people: Vec<(Jid, String)>,
    },
    /// A new call link, or why there is none.
    LinkCreated {
        media: &'static str,
        url: Result<String, String>,
    },
    /// Safety timeout for an incoming call whose terminate stanza never arrived.
    /// `ts` says which time it rang, should it have rung again since.
    IncomingTimedOut { call_id: String, ts: i64 },
}

/// Where a call goes, by what its offer or Calls said of it (`known`), else
/// under who the word of it came from: None when that is the call's own
/// address ("…@call"), as a group's is while it lasts.
fn place_of(known: Option<Offered>, from: &str, at: i64) -> Option<Offered> {
    let nobodys = |peer: &str| peer.ends_with("@call");
    if let Some(known) = known.filter(|known| !nobodys(&known.peer)) {
        let ts = if known.ts > 0 { known.ts } else { at };
        return Some(Offered { ts, ..known });
    }
    (!nobodys(from)).then(|| Offered {
        peer: from.to_owned(),
        caller: from.to_owned(),
        from_me: false,
        video: false,
        ts: at,
    })
}

fn phase_name(phase: Option<CallPhase>) -> &'static str {
    match phase {
        Some(CallPhase::Ringing) => "ringing",
        Some(CallPhase::Connecting | CallPhase::WaitingRoom) => "connecting",
        Some(CallPhase::Active) => "active",
        Some(CallPhase::Ended) => "ended",
        _ => "calling",
    }
}

/// How far a call is. The library never says that a group's is on: it is once
/// two are in it, one of them us.
fn phase_with(phase: Option<CallPhase>, roster: &[(Jid, String)]) -> &'static str {
    let in_it = roster.iter().filter(|(_, state)| state == "connected");
    match phase_name(phase) {
        "connecting" if in_it.count() > 1 => "active",
        phase => phase,
    }
}

impl Engine {
    // --- what WhatsApp says --------------------------------------------

    /// A call's signaling: an offer rings; a decline, an ending or an
    /// answer elsewhere closes what it was about.
    pub(super) fn call_signal(&mut self, call: &IncomingCall) {
        // It carries the name of who it is from, maybe one who never wrote.
        if let Some(name) = &call.notify {
            let from = call.participant.as_ref().unwrap_or(&call.from);
            if from.server.is_pn_family() || from.server.is_lid_family() {
                self.goes_by(&self.chat_id(from), name);
            }
        }
        self.note_signal(call);
        match &call.action {
            CallAction::Offer {
                call_id,
                is_video,
                group_jid,
                ..
            } => {
                let Some(Offered {
                    peer, caller, ts, ..
                }) = self.offer_came(call)
                else {
                    return;
                };
                // An offer kept while we were away: not rung. Nor a group's
                // without the call's people (answering one needs them).
                let group = group_jid.is_some() || call.group.is_some();
                if call.offline || (group && call.group.is_none()) {
                    return;
                }
                let made = call.timestamp.map(|at| at.as_secs());
                if let Some(made) = made {
                    self.calls.told_time(made);
                }
                if self.blocked.contains(&caller)
                    || self.calls.ringing.contains_key(call_id)
                    || self.calls.is_over(call_id, made, group)
                {
                    return;
                }
                // Busy with a call: the phone still rings, and it shows as missed.
                if self.calls.current.is_some() {
                    return;
                }
                self.calls.ringing.insert(
                    call_id.clone(),
                    Ringing {
                        call: Box::new(call.clone()),
                        peer: peer.clone(),
                        video: *is_video,
                        ts,
                        group,
                        caller: caller.clone(),
                    },
                );
                let inputs = self.inputs.clone();
                let timeout_id = call_id.clone();
                tokio::spawn(async move {
                    tokio::time::sleep(INCOMING_RING_FOR).await;
                    let _ = inputs.send(Input::Call(CallInput::IncomingTimedOut {
                        call_id: timeout_id,
                        ts,
                    }));
                });
                // Enforce WhatsApp's "Silence unknown callers" privacy setting synced from the phone.
                let unknown_silenced = !group
                    && self
                        .store
                        .meta(super::privacy::SILENCE_UNKNOWN_CALLERS)
                        .as_deref()
                        == Some("1")
                    && !self.store.is_known_caller(&caller);
                if unknown_silenced {
                    // Stay silent and don't interrupt with a call window; it will
                    // appear in Calls when missed/resolved, matching WhatsApp.
                    return;
                }
                // Chats/groups muted on the phone (or here) open silently without ringtone.
                let silenced = self.store.is_muted(&peer) || self.store.is_muted(&caller);
                let name = self.store.chat_name(&peer);
                self.emit.emit(&Event::CallIncoming {
                    id: call_id,
                    peer: &peer,
                    name,
                    video: *is_video,
                    group,
                    caller: self.store.chat_name(&caller),
                    silenced,
                });
            }
            CallAction::Accept { call_id, .. } if self.calls.ringing.contains_key(call_id) => {
                // Another of our devices (the phone) answered this incoming
                // call. Not a pre-accept: a device getting ready to.
                self.finish_ringing_elsewhere(call_id, true);
            }
            CallAction::Reject {
                call_id, reason, ..
            } => {
                // Only a person's no: "busy" is one device that can't, while
                // the others ring on.
                if reason.is_none()
                    && let Some(current) = &mut self.calls.current
                    && current.id == *call_id
                    && current.from_me
                    && !current.group
                    && current.answered.is_none()
                {
                    current.reason = Some("declined");
                } else if reason.is_none() && self.calls.ringing.contains_key(call_id) {
                    // Another of our devices explicitly declined the incoming call.
                    self.finish_ringing_elsewhere(call_id, false);
                } else if reason.is_none() {
                    let who = self.chat_id(call.participant.as_ref().unwrap_or(&call.from));
                    self.said_no(call_id, &who);
                }
            }
            CallAction::GroupUpdate { update }
                if self.calls.ringing.contains_key(&update.call_id) =>
            {
                let we_connected = update.participants.iter().any(|participant| {
                    participant.is_connected() && self.is_me(&self.chat_id(&participant.jid))
                });
                if we_connected {
                    self.finish_ringing_elsewhere(&update.call_id, true);
                }
            }
            CallAction::Terminate {
                call_id, reason, ..
            } if self.calls.ringing.contains_key(call_id) => match reason.as_deref() {
                Some("accepted_elsewhere") => self.finish_ringing_elsewhere(call_id, true),
                Some("rejected_elsewhere") => self.finish_ringing_elsewhere(call_id, false),
                _ => self.stop_ringing(call_id, "missed"),
            },
            CallAction::Terminate {
                call_id, reason, ..
            } => {
                if let Some(current) = &mut self.calls.current
                    && current.id == *call_id
                {
                    current.hung_up = true;
                }
                // Tried here, where it didn't connect, and taken on the
                // phone then: not a missed one.
                if reason.as_deref() == Some("accepted_elsewhere") {
                    self.calls.remember_ended(call_id);
                    let at = call.timestamp.map_or_else(now, |at| at.as_secs());
                    self.call_resolved(call_id, &call.from, at, "answered");
                    self.emit_calls();
                }
            }
            _ => {}
        }
    }

    /// What WhatsApp says of a call that rings here or did, in the log: how
    /// one device hears that another answered or declined shows nowhere else.
    fn note_signal(&self, call: &IncomingCall) {
        let id = call.action.call_id();
        let here = if self.calls.ringing.contains_key(id) {
            "ringing here"
        } else if self.calls.was_ended(id) {
            "over here"
        } else if self.calls.current.as_ref().is_some_and(|one| one.id == id) {
            "under way"
        } else {
            return;
        };
        let from = call.participant.as_ref().unwrap_or(&call.from);
        let from = if from.server == Server::Call {
            "its own address"
        } else if self.is_me(&self.chat_id(from)) {
            "a device of ours"
        } else {
            "somebody"
        };
        let why = |reason: &Option<String>| -> String {
            reason.as_deref().unwrap_or("-").chars().take(40).collect()
        };
        match &call.action {
            CallAction::Accept { .. } => log::info!("a call {here}: answered, says {from}"),
            CallAction::Reject { reason, .. } => {
                log::info!("a call {here}: declined ({}), says {from}", why(reason));
            }
            CallAction::Terminate { reason, .. } => {
                log::info!("a call {here}: ended ({}), says {from}", why(reason));
            }
            CallAction::GroupUpdate { update } => {
                let us = update
                    .participants
                    .iter()
                    .find(|one| self.is_me(&self.chat_id(&one.jid)))
                    .map_or_else(|| "not in it".to_owned(), |one| why(&one.state));
                let places = |all: bool| -> usize {
                    let devices = update
                        .participants
                        .iter()
                        .filter(|one| one.is_connected())
                        .flat_map(|one| &one.devices);
                    devices.filter(|one| all || one.pid.is_some()).count()
                };
                log::info!(
                    "a group's call {here}: we are {us}, says {from}; its {}th word, {} of {} devices have a place{}{}",
                    update.transaction_id,
                    places(false),
                    places(true),
                    if update.rekey_requested {
                        ", a new key is asked of us"
                    } else {
                        ""
                    },
                    if update.relay.is_some() {
                        ", with an address"
                    } else {
                        ""
                    }
                );
            }
            CallAction::EncRekey { rekey } => {
                log::info!(
                    "a group's call {here}: a key from {from} for its {}th word, sent again {} times",
                    rekey.transaction_id,
                    rekey.retry_count
                );
            }
            _ => {}
        }
    }

    /// Another of our devices (the phone) answered or declined a call ringing here.
    fn finish_ringing_elsewhere(&mut self, call_id: &str, accepted: bool) {
        self.calls.remember_ended(call_id);
        let Some(ringing) = self.calls.ringing.get(call_id) else {
            return;
        };
        let call = Call {
            id: call_id.to_owned(),
            peer: ringing.peer.clone(),
            from_me: false,
            ts: ringing.ts,
            duration: 0,
            video: ringing.video,
            result: if accepted { "answered" } else { "rejected" }.to_owned(),
            ..Call::default()
        };
        let caller = ringing.caller.clone();
        self.keep_call(&call);
        self.call_in_chat(&call, &caller);
        self.stop_ringing(
            call_id,
            if accepted {
                "elsewhere"
            } else {
                "declined_elsewhere"
            },
        );
        self.emit_calls();
    }

    /// Another of our devices (the phone) answered or declined a call (ringing here
    /// or resolved while offline/reconnecting).
    pub(super) fn call_ended_elsewhere(&mut self, ended: &CallEndedElsewhere) {
        let accepted = matches!(ended.outcome, ElsewhereOutcome::Accepted);
        if self.calls.ringing.contains_key(&ended.call_id) {
            self.finish_ringing_elsewhere(&ended.call_id, accepted);
            return;
        }
        self.calls.remember_ended(&ended.call_id);
        let at = ended.timestamp.as_secs();
        let result = if accepted { "answered" } else { "rejected" };
        self.call_resolved(&ended.call_id, &ended.from, at, result);
        self.emit_calls();
    }

    /// What came of a call that isn't ringing here (any more), in Calls and
    /// in its chat. Nowhere when all that is known of it is its own address:
    /// the phone's history says the rest.
    pub(super) fn call_resolved(&mut self, call_id: &str, from: &Jid, at: i64, result: &str) {
        let known = self.calls.offered(call_id).cloned().or_else(|| {
            let kept = self.store.call(call_id)?;
            Some(Offered {
                peer: kept.peer,
                caller: String::new(),
                from_me: kept.from_me,
                video: kept.video,
                ts: kept.ts,
            })
        });
        let Some(place) = place_of(known, &self.chat_id(from), at) else {
            log::info!("a call was {result}, but not whose it is: left to the phone's history");
            return;
        };
        let call = Call {
            id: call_id.to_owned(),
            peer: place.peer,
            from_me: place.from_me,
            ts: place.ts,
            duration: 0,
            video: place.video,
            result: result.to_owned(),
            ..Call::default()
        };
        self.keep_call(&call);
        self.call_in_chat(&call, &place.caller);
    }

    /// A synced call log entry from the phone arrived: if that call is still
    /// ringing here (for example, answered on the phone when no terminate
    /// stanza reached this device), stop ringing immediately.
    pub(super) fn resolve_ringing_from_log(&mut self, call_id: &str, result: &str) {
        // Ringing all the same, it rings again: this is of the time before.
        if self.calls.was_ended(call_id) {
            return;
        }
        if matches!(result, "answered" | "rejected" | "cancelled") {
            self.calls.remember_ended(call_id);
        }
        if !self.calls.ringing.contains_key(call_id) {
            return;
        }
        let reason = match result {
            "answered" => "elsewhere",
            "rejected" => "declined_elsewhere",
            _ => "missed",
        };
        self.stop_ringing(call_id, reason);
    }

    /// A ringing call missed (the caller gave up): its window closes.
    pub(super) fn missed_ringing(&mut self, call_id: &str) {
        if self.calls.ringing.contains_key(call_id) {
            self.stop_ringing(call_id, "missed");
        }
    }

    /// A call in its chat, as WhatsApp shows them there: its bubble (voice
    /// or video, missed, how long), at its time, from whoever called. Once
    /// per call (its id), however many times it is told — and upgraded if
    /// later sync data turns a missed call into an answered one or adds duration.
    pub(super) fn call_in_chat(&mut self, call: &Call, caller: &str) {
        self.call_in_chat_with(call, caller, 0, true);
    }

    /// The same, when it is known how many were in it. `new`: a line is
    /// written for it when it has no bubble; else only the one it has is
    /// told. A group's voice chat rings nobody, so is never missed.
    pub(super) fn call_in_chat_with(&mut self, call: &Call, caller: &str, joined: u32, new: bool) {
        if call.id.is_empty() || call.peer.is_empty() || call.ts <= 0 {
            return;
        }
        let missed = call.result != "answered" && !call.voice_chat;
        let what = super::content::call_what(call.voice_chat, call.video);
        let sender = if call.from_me {
            String::new()
        } else if caller.is_empty() {
            call.peer.clone()
        } else {
            caller.to_owned()
        };
        let sender_name = if sender.is_empty() {
            String::new()
        } else {
            self.store.chat_name(&sender)
        };
        let message = crate::store::Message {
            id: format!("call-{}", call.id),
            chat: call.peer.clone(),
            sender,
            sender_name,
            from_me: call.from_me,
            ts: call.ts,
            kind: "call".to_owned(),
            text: super::content::call_label(missed, what, call.duration),
            caption: if missed { "missed" } else { "" }.to_owned(),
            file_name: what.to_owned(),
            duration: u32::try_from(call.duration).unwrap_or(0),
            width: joined,
            ..crate::store::Message::default()
        };
        // In a chat whose messages disappear, it goes as they do: those
        // since the timer was turned on (or all, when that isn't known).
        let (seconds, since) = self.store.disappearing(&message.chat);
        let mut message = message;
        if seconds > 0 && message.ts >= since {
            message.expiration = seconds;
        }
        // Whoever called may have sent a message of it: that is its bubble.
        if let Some(id) = self.store.message_of_call(&message) {
            message.id = id;
            self.call_told(&message);
            return;
        }
        // Not unread, and no notification: the call itself rang.
        if !new || matches!(self.file(message.clone(), false), Ok(false)) {
            self.call_told(&message);
        }
    }

    /// More of a call that has its bubble already (`told` names it): kept,
    /// and shown, when it says something new.
    pub(super) fn call_told(&mut self, told: &Message) {
        let Some(merged) = self
            .store
            .message(&told.chat, &told.id)
            .and_then(|kept| super::content::merged_call(&kept, told))
        else {
            return;
        };
        if !self.store.set_call_message(&merged).unwrap_or(false) {
            return;
        }
        let mut message = merged;
        self.decorate(&told.chat, std::slice::from_mut(&mut message));
        self.emit.emit(&Event::Message { message: &message });
        self.chats_changed();
    }

    /// The message whoever called sends of a call: it takes the place of the
    /// line written here for the same call, and what that knew of it.
    pub(super) fn call_message_came(&mut self, message: &mut Message) {
        if message.kind != "call" || message.file_name.is_empty() {
            return;
        }
        let Some(line) = self.store.line_of_call(message) else {
            return;
        };
        if let Some(kept) = self.store.message(&message.chat, &line)
            && let Some(merged) = super::content::merged_call(message, &kept)
        {
            *message = merged;
        }
        let ids = [line];
        if self.store.remove_messages(&message.chat, &ids).is_ok() {
            self.emit.emit(&Event::Expired {
                chat: &message.chat,
                ids: &ids,
            });
        }
    }

    /// How many were in the call a message tells of, now its sender (who
    /// started it) is known; and whether we were, when it says.
    pub(super) fn people_in_call(&self, message: &mut Message, body: &wa::Message) {
        use wa::message::call_log_message::CallOutcome;
        if message.kind != "call" {
            return;
        }
        let Some(call) = body.get_base_message().call_log_messsage.as_option() else {
            return;
        };
        let was_in = |outcome: Option<CallOutcome>| {
            matches!(
                outcome,
                Some(
                    CallOutcome::CONNECTED | CallOutcome::ACCEPTED_ELSEWHERE | CallOutcome::ONGOING
                )
            )
        };
        let listed = call.participants.iter().filter_map(|person| {
            Some((
                self.person_in_call(person.jid.as_deref()?),
                was_in(person.call_outcome),
            ))
        });
        let starter = if message.from_me { ME } else { &message.sender };
        message.width = super::content::joined(
            listed,
            &[starter],
            call.call_outcome == Some(CallOutcome::ONGOING),
        );
        // Its outcome is the call's; ours is by our name.
        let ours = call
            .participants
            .iter()
            .find(|person| {
                person
                    .jid
                    .as_deref()
                    .is_some_and(|id| self.person_in_call(id) == ME)
            })
            .and_then(|person| person.call_outcome);
        if ours.is_some() && !message.from_me && message.file_name != "voice_chat" {
            let missed = !was_in(ours);
            message.caption = if missed { "missed" } else { "" }.to_owned();
            message.text =
                super::content::call_label(missed, &message.file_name, i64::from(message.duration));
        }
    }

    /// A line in the log of what a call's message says, nobody named.
    pub(super) fn log_call_message(&self, message: &Message, body: &wa::Message, how: &str) {
        if let Some(call) = body.get_base_message().call_log_messsage.as_option() {
            log::info!(
                "a call's message, {how}: {:?} {:?}, {:?} s, {} listed, {} joined",
                call.call_type,
                call.call_outcome,
                call.duration_secs,
                call.participants.len(),
                message.width
            );
        }
    }

    /// The same for a call of the phone's history, started by `starter`. It
    /// lists the others: a call we answered had us too.
    pub(super) fn people_in_record(&self, record: &wa::CallLogRecord, starter: &str) -> u32 {
        use wa::call_log_record::CallResult;
        let listed = record.participants.iter().filter_map(|person| {
            Some((
                self.person_in_call(person.user_jid.as_deref()?),
                super::sections::call_result(person.call_result) == "answered",
            ))
        });
        let us = match record.call_result {
            Some(CallResult::CONNECTED | CallResult::ACCEPTEDELSEWHERE) => ME,
            _ => "",
        };
        super::content::joined(
            listed,
            &[starter, us],
            record.call_result == Some(CallResult::ONGOING),
        )
    }

    /// The others in a call of the phone's history, each once: whoever
    /// called (`caller`, empty for ours) first.
    pub(super) fn others_in_record(&self, record: &wa::CallLogRecord, caller: &str) -> Vec<String> {
        let mut others: Vec<String> = Vec::new();
        let listed = record
            .participants
            .iter()
            .filter_map(|person| person.user_jid.as_deref())
            .map(|id| self.person_in_call(id));
        for id in std::iter::once(caller.to_owned()).chain(listed) {
            if !id.is_empty() && id != ME && !others.contains(&id) {
                others.push(id);
            }
        }
        others
    }

    /// One id for each person, by number or by LID, and one for us.
    fn person_in_call(&self, id: &str) -> String {
        let id = id
            .parse::<Jid>()
            .map_or_else(|_| id.to_owned(), |jid| self.chat_id(&jid));
        if self.is_me(&id) { ME.to_owned() } else { id }
    }

    /// A call that couldn't even start: its window is told.
    fn failed_at_once(&self, id: &str, peer: &str, from_me: bool, detail: &str) {
        self.emit.emit(&Event::CallState(CallState {
            id,
            peer,
            name: String::new(),
            from_me,
            video: false,
            state: "ended",
            answered: 0,
            muted: false,
            they_muted: false,
            they_share: false,
            picture: 0,
            asks: "",
            weak: "",
            hand_raised: false,
            link: false,
            reason: "failed",
            detail,
            group: false,
            participants: Vec::new(),
        }));
    }

    fn stop_ringing(&mut self, call_id: &str, reason: &str) {
        let Some(ringing) = self.calls.ringing.remove(call_id) else {
            return;
        };
        let name = self.store.chat_name(&ringing.peer);
        self.emit.emit(&Event::CallState(CallState {
            id: call_id,
            peer: &ringing.peer,
            name,
            from_me: false,
            video: ringing.video,
            state: "ended",
            answered: 0,
            muted: false,
            they_muted: false,
            they_share: false,
            picture: 0,
            asks: "",
            weak: "",
            hand_raised: false,
            link: false,
            reason,
            detail: "",
            group: ringing.group,
            participants: Vec::new(),
        }));
    }

    // --- what the user does ---------------------------------------------

    /// Calls a person, with our camera on when it is a video call.
    pub(super) fn start_call(&mut self, chat: &str, video: bool, mic: Wanted, speaker: Wanted) {
        match chat.parse::<Jid>() {
            Ok(jid) => self.place_call(chat, Target::Person(jid), video, mic, speaker),
            Err(_) => self.failed_at_once("", chat, true, "not a person"),
        }
    }

    /// Calls a group: its members, or `members` when picked (as WhatsApp asks
    /// for a group past a call's size), with our camera on when with `video`.
    pub(super) fn start_group_call(
        &mut self,
        chat: &str,
        members: &[String],
        video: bool,
        mic: Wanted,
        speaker: Wanted,
    ) {
        let Ok(group) = chat.parse::<Jid>() else {
            self.failed_at_once("", chat, true, "not a group");
            return;
        };
        let members = members
            .iter()
            .filter_map(|member| member.parse::<Jid>().ok())
            .collect();
        self.place_call(chat, Target::Group { group, members }, video, mic, speaker);
    }

    fn place_call(
        &mut self,
        peer: &str,
        target: Target,
        video: bool,
        mic: Wanted,
        speaker: Wanted,
    ) {
        // Another call under way: the app doesn't offer a second.
        if self.calls.current.is_some() {
            return;
        }
        let Some(client) = self.client.clone() else {
            self.failed_at_once("", peer, true, "not connected");
            return;
        };
        let group = matches!(target, Target::Group { .. });
        self.calls.generation += 1;
        let generation = self.calls.generation;
        let sight = sights(
            video
                .then(|| Sight::open(generation, &self.inputs, true, group))
                .flatten(),
        );
        self.calls.current = Some(Current {
            from_me: true,
            state: "calling",
            group,
            ..Current::new(generation, peer, sight.clone())
        });
        self.emit_call("", "");
        self.tell_if_video_is_off(video);
        let inputs = self.inputs.clone();
        let mute = self.mute_of_call();
        tokio::spawn(async move {
            let mut devices = None;
            let handle = async {
                let audio = tokio::task::spawn_blocking(move || call_audio::open(&mic, &speaker))
                    .await
                    .map_err(|error| error.to_string())??;
                let sound = Sound::of(&audio);
                devices = Some(Box::new(audio.devices));
                let voip = client.voip();
                // Three kinds of call, begun alike.
                macro_rules! begun {
                    ($call:expr) => {
                        with_sound!($call, false, audio, sight, group, mute, sound)
                            .start()
                            .await
                    };
                }
                let started = match &target {
                    Target::Person(jid) => begun!(voip.call(jid)),
                    Target::Group { group, members } if members.is_empty() => {
                        begun!(voip.group_call_by_id(group))
                    }
                    Target::Group { group, members } => {
                        begun!(voip.group_call(members).group(group.clone()))
                    }
                };
                let handle = started.map_err(|error| error.to_string())?;
                if let Some(sight) = sight.get() {
                    sight.screen.of(&handle);
                }
                watch(&handle, generation, &inputs, sound, sight);
                Ok::<_, String>(handle)
            }
            .await;
            if handle.is_ok() {
                let inputs = inputs.clone();
                tokio::spawn(async move {
                    tokio::time::sleep(RING_FOR).await;
                    let _ = inputs.send(Input::Call(CallInput::RangOut {
                        generation,
                        late: false,
                    }));
                });
            }
            let _ = inputs.send(Input::Call(CallInput::Started {
                generation,
                handle,
                devices,
            }));
        });
    }

    /// Adds people to the group call under way (they ring).
    pub(super) fn invite_to_call(&mut self, people: &[String]) {
        let Some(handle) = self
            .calls
            .current
            .as_ref()
            .and_then(|current| current.handle.clone())
        else {
            return;
        };
        let inputs = self.inputs.clone();
        let people: Vec<Jid> = people
            .iter()
            .filter_map(|person| person.parse::<Jid>().ok())
            .collect();
        tokio::spawn(async move {
            for person in people {
                if let Err(error) = handle.invite_participant(&person).await {
                    let _ = inputs.send(Input::Error(format!("Couldn't add to the call: {error}")));
                }
            }
        });
    }

    /// Rings again someone of the group call who didn't answer, or left.
    pub(super) fn ring_again(&mut self, person: &str) {
        let Some((handle, generation)) = self
            .calls
            .current
            .as_ref()
            .and_then(|current| Some((current.handle.clone()?, current.generation)))
        else {
            return;
        };
        let id = person.to_owned();
        let Ok(person) = person.parse::<Jid>() else {
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            if let Err(error) = handle.ring_participant(&person).await {
                let _ = inputs.send(Input::Error(format!("Couldn't ring them again: {error}")));
                return;
            }
            let _ = inputs.send(Input::Call(CallInput::Rung {
                generation,
                person: id,
                rings: true,
            }));
        });
    }

    /// Somebody of the call rings from now on, or did so long enough without
    /// an answer: the server needn't say either.
    fn rung(&mut self, person: &str, rings: bool) {
        let Some(current) = self.calls.current.as_mut() else {
            return;
        };
        let Some(seat) = current.seats.get_mut(person) else {
            return;
        };
        if rings {
            seat.rings_till = Some(Instant::now() + RING_FOR);
            seat.out = true;
            seat.declined = false;
            current.over_after_ringing(person, &self.inputs);
        } else if seat.rings_till.is_none_or(|till| till <= Instant::now()) {
            seat.out = true;
        }
        self.seats_changed();
    }

    /// Somebody of a group's call said no: known at once, before the server
    /// says how they are, and also when that is the word it had already.
    fn said_no(&mut self, call_id: &str, person: &str) {
        let seat = self
            .calls
            .current
            .as_mut()
            .filter(|current| current.id == call_id)
            .and_then(|current| current.seats.get_mut(person))
            .filter(|seat| seat.state != "connected");
        if let Some(seat) = seat {
            seat.out = true;
            seat.declined = true;
            seat.rings_till = None;
            self.seats_changed();
        }
    }

    /// Shows the call's people as their seats have them now.
    fn seats_changed(&mut self) {
        let Some(current) = self.calls.current.as_mut() else {
            return;
        };
        let mut changed = false;
        for (id, state) in &mut current.people {
            if let Some(seat) = current.seats.get(id) {
                changed |= *state != seat.is();
                *state = seat.is();
            }
        }
        if changed {
            self.emit_call("", "");
        }
    }

    /// A new call link (`audio` or `video`): a `call_link` event.
    pub(super) fn create_call_link(&mut self, media: &str) {
        let Some(client) = self.client.clone() else {
            self.emit.emit(&Event::CallLink {
                url: "",
                media: "",
                error: "not connected",
            });
            return;
        };
        let (media, kind) = link_media(media);
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let url = client
                .voip()
                .create_call_link(kind)
                .await
                .map(|link| link_url(&link.token, link.media))
                .map_err(|error| error.to_string());
            let _ = inputs.send(Input::Call(CallInput::LinkCreated { media, url }));
        });
    }

    /// Joins a call link's call, a video one with our `camera` on or off,
    /// asking those without WhatsApp to wait for approval when `approval`.
    pub(super) fn join_call_link(
        &mut self,
        url: &str,
        media: &str,
        camera: bool,
        approval: bool,
        mic: Wanted,
        speaker: Wanted,
    ) {
        if self.calls.current.is_some() {
            return;
        }
        let Some(client) = self.client.clone() else {
            self.failed_at_once("", url, true, "not connected");
            return;
        };
        let (_, kind) = link_media(media);
        self.calls.generation += 1;
        let generation = self.calls.generation;
        let video = kind == CallLinkMedia::Video;
        let sight = sights(
            video
                .then(|| Sight::open(generation, &self.inputs, camera, true))
                .flatten(),
        );
        if video && sight.get().is_none() {
            // A video link's call can't be joined with voice only.
            self.failed_at_once("", url, true, "no picture can be made");
            return;
        }
        self.calls.current = Some(Current {
            from_me: true,
            state: "connecting",
            link: true,
            // A call link's call is a group call: its people show.
            group: true,
            ..Current::new(generation, url, sight.clone())
        });
        self.emit_call("", "");
        let inputs = self.inputs.clone();
        let mute = self.mute_of_call();
        // The token: the library reads its own address form ("/audio/"), not
        // WhatsApp's shared one ("/voice/").
        let url = link_token(url).to_owned();
        tokio::spawn(async move {
            let mut devices = None;
            let handle = async {
                let audio = tokio::task::spawn_blocking(move || call_audio::open(&mic, &speaker))
                    .await
                    .map_err(|error| error.to_string())??;
                let sound = Sound::of(&audio);
                devices = Some(Box::new(audio.devices));
                let voip = client.voip();
                let call = voip.call_link(&url, kind);
                let handle = with_sound!(call, false, audio, sight, true, mute, sound)
                    .start()
                    .await
                    .map_err(|error| error.to_string())?;
                if let Some(sight) = sight.get() {
                    sight.screen.of(&handle);
                }
                watch(&handle, generation, &inputs, sound, sight);
                if approval {
                    let _ = handle.set_approval_required(true).await;
                }
                Ok::<_, String>(handle)
            }
            .await;
            let _ = inputs.send(Input::Call(CallInput::Started {
                generation,
                handle,
                devices,
            }));
        });
    }

    /// Answers a call ringing here, a video call with our camera on or not.
    pub(super) fn accept_call(
        &mut self,
        id: &str,
        muted: bool,
        camera: bool,
        mic: Wanted,
        speaker: Wanted,
    ) {
        if self.calls.current.is_some() {
            return;
        }
        let Some(client) = self.client.clone() else {
            self.failed_at_once(id, "", false, "not connected");
            return;
        };
        // Gone meanwhile (the caller gave up): its window is told.
        let Some(ringing) = self.calls.ringing.remove(id) else {
            self.emit.emit(&Event::CallState(CallState {
                id,
                peer: "",
                name: String::new(),
                from_me: false,
                video: false,
                state: "ended",
                answered: 0,
                muted: false,
                they_muted: false,
                they_share: false,
                picture: 0,
                asks: "",
                weak: "",
                hand_raised: false,
                link: false,
                reason: "missed",
                detail: "",
                group: false,
                participants: Vec::new(),
            }));
            return;
        };
        self.calls.generation += 1;
        let generation = self.calls.generation;
        let sight = sights(
            ringing
                .video
                .then(|| Sight::open(generation, &self.inputs, camera, ringing.group))
                .flatten(),
        );
        self.calls.current = Some(Current {
            id: id.to_owned(),
            video: ringing.video,
            ts: ringing.ts,
            state: "connecting",
            muted,
            mute: Arc::new(Mute::new(muted)),
            group: ringing.group,
            caller: ringing.caller.clone(),
            ..Current::new(generation, &ringing.peer, sight.clone())
        });
        self.emit_call("", "");
        self.tell_if_video_is_off(ringing.video);
        let inputs = self.inputs.clone();
        let mute = self.mute_of_call();
        let group = ringing.group;
        let call = ringing.call;
        tokio::spawn(async move {
            let audio = tokio::task::spawn_blocking(move || call_audio::open(&mic, &speaker))
                .await
                .map_err(|error| error.to_string())
                .and_then(|opened| opened);
            let mut devices = None;
            let handle = match audio {
                Ok(audio) => {
                    let sound = Sound::of(&audio);
                    devices = Some(Box::new(audio.devices));
                    if let Some(offered) = &call.group {
                        log::info!(
                            "a group's call answered here: the address of its sound {}",
                            if offered.relay.is_some() || call.media().is_some() {
                                "came with it"
                            } else {
                                "is still to come"
                            }
                        );
                    }
                    let voip = client.voip();
                    let answer = voip.accept(&call);
                    let started = with_sound!(answer, true, audio, sight, group, mute, sound)
                        .start()
                        .await
                        .map_err(|error| error.to_string());
                    if let Ok(handle) = &started {
                        if let Some(sight) = sight.get() {
                            sight.screen.of(handle);
                            // Answering says our camera is on: that it is
                            // off is said at once, if it is.
                            let (sight, call) = (sight.clone(), handle.clone());
                            let client = client.clone();
                            tokio::spawn(async move {
                                let _ = sight.camera.settle(&call, &sight.screen, &client).await;
                            });
                        }
                        watch(handle, generation, &inputs, sound, sight);
                    }
                    started
                }
                Err(error) => {
                    // No microphone or speaker: the caller isn't left ringing.
                    decline(&client, &call).await;
                    Err(error)
                }
            };
            let _ = inputs.send(Input::Call(CallInput::Started {
                generation,
                handle,
                devices,
            }));
        });
    }

    /// Declines a call ringing here: the caller hears it was declined.
    pub(super) fn decline_call(&mut self, id: &str) {
        self.calls.remember_ended(id);
        let Some(ringing) = self.calls.ringing.remove(id) else {
            return;
        };
        if let Some(client) = self.client.clone() {
            let call = ringing.call;
            tokio::spawn(async move { decline(&client, &call).await });
        }
        let declined = Call {
            id: id.to_owned(),
            peer: ringing.peer,
            from_me: false,
            ts: ringing.ts,
            duration: 0,
            video: ringing.video,
            result: "rejected".to_owned(),
            ..Call::default()
        };
        let _ = self.store.add_call(&declined);
        self.call_in_chat(&declined, &ringing.caller);
        self.emit_calls();
    }

    /// Hangs up the call under way (or gives up calling).
    pub(super) fn end_call(&mut self) {
        let Some(current) = &self.calls.current else {
            return;
        };
        if let Some(handle) = current.handle.clone() {
            tokio::spawn(async move {
                handle.terminate().await;
            });
        }
        // A call still being set up is ended once it is (see `Started`).
        let reason = if current.answered.is_some() {
            "ended"
        } else {
            "cancelled"
        };
        self.finish_call(reason, "");
    }

    /// Moves the call under way to other devices (picked in its window).
    pub(super) fn set_call_devices(&mut self, mic: Wanted, speaker: Wanted) {
        let Some(current) = &mut self.calls.current else {
            return;
        };
        match current.devices.clone() {
            Some(devices) => switch_devices(devices, mic, speaker),
            // Still opening: once it has.
            None => current.switch_to = Some((mic, speaker)),
        }
    }

    /// Tells the other side of our camera, once the call is answered: before
    /// that the library would let go of both pictures for it.
    pub(super) fn settle_camera(&self) {
        let Some(current) = &self.calls.current else {
            return;
        };
        let (Some(sight), Some(handle), "active", true) = (
            current.sight.get().cloned(),
            current.handle.clone(),
            current.state,
            current.upgrade.is_video(),
        ) else {
            return;
        };
        let Some(client) = self.client.clone() else {
            return;
        };
        let generation = current.generation;
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            if let Err(error) = sight.camera.settle(&handle, &sight.screen, &client).await {
                log::warn!("call: our picture not turned on: {error}");
                let _ = inputs.send(Input::Call(CallInput::CameraFailed { generation }));
            }
        });
    }

    pub(super) fn mute_call(&mut self, muted: bool) {
        let Some(current) = &mut self.calls.current else {
            return;
        };
        current.muted = muted;
        current.mute.want(muted);
        current.tell_muted(&self.inputs);
        self.emit_call("", "");
    }

    /// Whether our microphone is off in the call under way, for what sends
    /// its sound.
    fn mute_of_call(&self) -> Arc<Mute> {
        self.calls
            .current
            .as_ref()
            .map(|current| current.mute.clone())
            .unwrap_or_default()
    }

    /// Sends an emoji reaction during a group call.
    pub(super) fn call_reaction(&mut self, emoji: String) {
        let emoji = emoji.trim().to_owned();
        if emoji.is_empty() {
            return;
        }
        let Some(current) = &self.calls.current else {
            return;
        };
        if let Some(handle) = current.handle.clone()
            && let Err(error) = handle.send_reaction(emoji.clone())
        {
            log::debug!("call reaction not sent: {error}");
        }
        // Echo locally so our own reaction animates on screen immediately.
        self.emit.emit(&Event::CallReaction {
            id: &current.id,
            participant: "",
            name: "You".to_owned(),
            emoji: &emoji,
            removed: false,
        });
    }

    /// Raises or lowers our hand during a group call.
    pub(super) fn call_raise_hand(&mut self, raised: bool) {
        let Some(current) = &mut self.calls.current else {
            return;
        };
        current.hand_raised = raised;
        if let Some(handle) = current.handle.clone() {
            let inputs = self.inputs.clone();
            tokio::spawn(async move {
                if let Err(error) = handle.set_hand_raised(raised).await {
                    let _ = inputs.send(Input::Error(format!(
                        "Couldn't raise or lower your hand: {error}"
                    )));
                }
            });
        }
        self.emit_call("", "");
    }

    /// Admits or denies a waiting-room user on a call link.
    pub(super) fn call_waiting_action(&mut self, user: &str, admit: bool) {
        let Some(handle) = self
            .calls
            .current
            .as_ref()
            .and_then(|current| current.handle.clone())
        else {
            return;
        };
        let Ok(jid) = user.parse::<Jid>() else {
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let result = if admit {
                handle.admit_waiting_user(&jid).await
            } else {
                handle.deny_waiting_user(&jid).await
            };
            if let Err(error) = result {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't update the waiting room: {error}"
                )));
            }
        });
    }

    /// Turns "Require approval to join" on or off for a call-link call.
    pub(super) fn call_approval(&mut self, enabled: bool) {
        let Some(handle) = self
            .calls
            .current
            .as_ref()
            .and_then(|current| current.handle.clone())
        else {
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            if let Err(error) = handle.set_approval_required(enabled).await {
                let _ = inputs.send(Input::Error(format!(
                    "Couldn't change the approval setting: {error}"
                )));
            }
        });
    }

    // --- what the call's tasks say ---------------------------------------

    pub(super) fn call_input(&mut self, input: CallInput) {
        if let CallInput::LinkCreated { media, url } = &input {
            let (url, error) = match url {
                Ok(url) => (url.as_str(), ""),
                Err(error) => ("", error.as_str()),
            };
            self.emit.emit(&Event::CallLink { url, media, error });
            return;
        }
        if let CallInput::Offer(call) = &input {
            self.offer_read(call);
            return;
        }
        if let CallInput::IncomingTimedOut { call_id, ts } = &input {
            if self
                .calls
                .ringing
                .get(call_id)
                .is_some_and(|ringing| ringing.ts == *ts)
            {
                self.stop_ringing(call_id, "missed");
            }
            return;
        }
        let generation = match &input {
            CallInput::Started { generation, .. }
            | CallInput::Phase { generation, .. }
            | CallInput::Ended { generation, .. }
            | CallInput::RangOut { generation, .. }
            | CallInput::DeviceGone { generation, .. }
            | CallInput::Notice { generation, .. }
            | CallInput::Levels { generation, .. }
            | CallInput::Speaking { generation, .. }
            | CallInput::Picture { generation, .. }
            | CallInput::WithVideo { generation, .. }
            | CallInput::CameraFailed { generation }
            | CallInput::TheirVideo { generation, .. }
            | CallInput::VideoAnswered { generation, .. }
            | CallInput::Weak { generation, .. }
            | CallInput::Reaction { generation, .. }
            | CallInput::HandRaised { generation, .. }
            | CallInput::MuteStays { generation, .. }
            | CallInput::TheirMute { generation, .. }
            | CallInput::TheirScreen { generation, .. }
            | CallInput::WaitingRoom { generation, .. }
            | CallInput::Rung { generation, .. }
            | CallInput::Roster { generation, .. } => *generation,
            CallInput::LinkCreated { .. }
            | CallInput::IncomingTimedOut { .. }
            | CallInput::Offer(_) => return,
        };
        let current_generation = self
            .calls
            .current
            .as_ref()
            .map(|current| current.generation);
        if current_generation != Some(generation) {
            // A call already over: one set up meanwhile is ended at once.
            if let CallInput::Started {
                handle: Ok(handle), ..
            } = input
            {
                tokio::spawn(async move {
                    handle.terminate().await;
                });
            }
            return;
        }
        match input {
            CallInput::Rung { person, rings, .. } => self.rung(&person, rings),
            CallInput::Roster { people, .. } => {
                self.roster_changed(people);
            }
            CallInput::Picture {
                of: Some(of),
                number,
                ..
            } => {
                let id = self.chat_id(&of);
                let Some(current) = self.calls.current.as_mut() else {
                    return;
                };
                if number == 0 {
                    current.pictures.remove(&id);
                } else {
                    // It began just now: their camera is on, whatever they
                    // said before.
                    current.dark.remove(&id);
                    current.pictures.insert(id, number);
                }
                current.screens_stand_still();
                self.emit_call("", "");
            }
            CallInput::Reaction {
                participant,
                emoji,
                removed,
                ..
            } => {
                let id = self
                    .calls
                    .current
                    .as_ref()
                    .map(|c| c.id.clone())
                    .unwrap_or_default();
                let pid = self.chat_id(&participant);
                let name = if self.is_me(&pid) {
                    "You".to_owned()
                } else {
                    self.store.chat_name(&pid)
                };
                self.emit.emit(&Event::CallReaction {
                    id: &id,
                    participant: &pid,
                    name,
                    emoji: emoji.as_deref().unwrap_or(""),
                    removed,
                });
            }
            CallInput::HandRaised {
                participant,
                raised,
                ..
            } => {
                let pid = self.chat_id(&participant);
                let is_me = self.is_me(&pid);
                if let Some(current) = self.calls.current.as_mut() {
                    if is_me {
                        current.hand_raised = raised;
                    } else if raised {
                        current.raised_hands.insert(pid.clone());
                    } else {
                        current.raised_hands.remove(&pid);
                    }
                    let id = current.id.clone();
                    let name = if is_me {
                        "You".to_owned()
                    } else {
                        self.store.chat_name(&pid)
                    };
                    self.emit.emit(&Event::CallHandRaised {
                        id: &id,
                        participant: if is_me { "" } else { &pid },
                        name,
                        raised,
                    });
                    self.emit_call("", "");
                }
            }
            CallInput::TheirMute {
                participant, muted, ..
            } => {
                let id = self.chat_id(&participant);
                // Another of our own devices: not what this window shows.
                if self.is_me(&id) {
                    return;
                }
                if let Some(current) = self.calls.current.as_mut() {
                    let changed = if muted {
                        current.silent.insert(id)
                    } else {
                        current.silent.remove(&id)
                    };
                    if changed {
                        self.emit_call("", "");
                    }
                }
            }
            CallInput::TheirScreen {
                participant,
                shares,
                ..
            } => self.their_screen(&participant, shares),
            CallInput::WaitingRoom {
                enabled,
                is_admin,
                users,
                ..
            } => {
                let id = self
                    .calls
                    .current
                    .as_ref()
                    .map(|c| c.id.clone())
                    .unwrap_or_default();
                let people: Vec<WaitingPerson> = users
                    .into_iter()
                    .map(|(jid, state)| {
                        let cid = self.chat_id(&jid);
                        let name = self.store.chat_name(&cid);
                        WaitingPerson {
                            id: cid,
                            jid: jid.to_string(),
                            name,
                            state,
                        }
                    })
                    .collect();
                self.emit.emit(&Event::CallWaitingRoom {
                    id: &id,
                    enabled,
                    is_admin,
                    users: people,
                });
            }
            other => {
                let Some(current) = self.calls.current.as_mut() else {
                    return;
                };
                match other {
                    CallInput::Started {
                        handle, devices, ..
                    } => match handle {
                        Ok(handle) => {
                            current.id = handle.call_id().to_owned();
                            let devices = devices.map(|devices| Arc::new(Mutex::new(*devices)));
                            current.devices.clone_from(&devices);
                            // Other devices picked while it was set up.
                            if let (Some(devices), Some((mic, speaker))) =
                                (devices, current.switch_to.take())
                            {
                                switch_devices(devices, mic, speaker);
                            }
                            current.handle = Some(handle);
                            if current.muted {
                                current.tell_muted(&self.inputs);
                            }
                            self.settle_camera();
                            self.emit_call("", "");
                        }
                        Err(error) => {
                            log::warn!("call failed: {error}");
                            self.finish_call("failed", &error);
                        }
                    },
                    CallInput::Phase { phase, .. } => {
                        if phase == current.state || phase == "ended" {
                            return;
                        }
                        // An answered call doesn't go back to ringing, and one we
                        // answer never shows as calling.
                        if (current.answered.is_some() && phase != "active")
                            || ((!current.from_me || current.link)
                                && matches!(phase, "calling" | "ringing"))
                        {
                            return;
                        }
                        // A group call we make is answered once one of its people is
                        // in it, not when its media is up: till then it rings.
                        if phase == "active"
                            && current.group
                            && current.from_me
                            && !current.link
                            && current.answered.is_none()
                        {
                            if current.state != "ringing" {
                                current.state = "ringing";
                                self.emit_call("", "");
                            }
                            return;
                        }
                        current.state = phase;
                        if phase == "active" && current.answered.is_none() {
                            current.answered = Some(now());
                            // A mute chosen while it rang is said now it is answered.
                            if current.muted {
                                current.tell_muted(&self.inputs);
                            }
                        }
                        if phase == "active" {
                            if let Some(sight) = current.sight.get()
                                && current.upgrade.is_video()
                            {
                                sight.camera.answered();
                            }
                            self.settle_camera();
                            self.follow_group_video();
                        }
                        self.emit_call("", "");
                    }
                    CallInput::Ended { trouble, .. } => {
                        // The library ends every call with its connection and
                        // says no more of it than of one that was hung up.
                        let cut = !current.hung_up
                            && self
                                .client
                                .as_ref()
                                .is_some_and(|client| !client.is_socket_connected());
                        let trouble =
                            trouble.or_else(|| cut.then(|| "the connection was lost".to_owned()));
                        let reason = match (current.reason, current.answered, current.from_me) {
                            (Some(reason), _, _) => reason,
                            (None, Some(_), _) if trouble.is_some() => "lost",
                            (None, Some(_), _) => "ended",
                            (None, None, _) if trouble.is_some() => "failed",
                            (None, None, true) => "unanswered",
                            (None, None, false) => "failed",
                        };
                        let detail = trouble.unwrap_or_default();
                        self.finish_call(reason, &detail);
                    }
                    CallInput::RangOut { late, .. } => {
                        // Answered in the last moment, its sound on the way.
                        // A group's is so also with nobody in it yet.
                        if !late
                            && current.answered.is_none()
                            && current.state == "connecting"
                            && !current.group
                            && !current.link
                        {
                            let generation = current.generation;
                            let inputs = self.inputs.clone();
                            tokio::spawn(async move {
                                tokio::time::sleep(CONNECTS_WITHIN).await;
                                let _ = inputs.send(Input::Call(CallInput::RangOut {
                                    generation,
                                    late: true,
                                }));
                            });
                        } else if current.answered.is_none() {
                            current.reason = Some("unanswered");
                            if let Some(handle) = current.handle.clone() {
                                tokio::spawn(async move {
                                    handle.terminate().await;
                                });
                            }
                            self.finish_call("unanswered", "");
                        }
                    }
                    CallInput::Notice { notice, .. } => {
                        let id = current.id.clone();
                        self.emit.emit(&Event::CallNotice { id: &id, notice });
                    }
                    CallInput::DeviceGone {
                        generation,
                        mic,
                        speaker,
                    } => {
                        if let Some(devices) = current.devices.clone() {
                            let inputs = self.inputs.clone();
                            tokio::task::spawn_blocking(move || {
                                let mut devices = devices
                                    .lock()
                                    .unwrap_or_else(std::sync::PoisonError::into_inner);
                                for notice in devices.leave_gone(mic, speaker) {
                                    let _ = inputs.send(Input::Call(CallInput::Notice {
                                        generation,
                                        notice,
                                    }));
                                }
                            });
                        }
                    }
                    CallInput::Picture { number, .. } => {
                        // The last word of the picture it had as a person's.
                        current.picture = if current.group { 0 } else { number };
                        current.screens_stand_still();
                        self.emit_call("", "");
                    }
                    CallInput::WithVideo { video, .. } => {
                        current.with_video = Some(video);
                        self.follow_group_video();
                    }
                    CallInput::TheirVideo {
                        from, state, token, ..
                    } => {
                        // Their screen goes with their picture, said or not:
                        // now, not after one they share next.
                        if camera_on(state) == Some(false) {
                            self.their_screen(&from, false);
                        }
                        self.their_video(&from, state, token);
                    }
                    CallInput::VideoAnswered { answer, .. } => self.video_answered(answer),
                    CallInput::Weak { why, .. } => {
                        current.weak = why;
                        self.emit_call("", "");
                    }
                    CallInput::CameraFailed { .. } => {
                        let mut notice = "camera_failed";
                        if let Some(sight) = current.sight.get() {
                            if sight.camera.shares() {
                                notice = "screen_failed";
                            }
                            sight.camera.turn(false);
                        }
                        let id = current.id.clone();
                        self.emit.emit(&Event::CallNotice { id: &id, notice });
                        self.settle_camera();
                    }
                    CallInput::MuteStays { muted, .. } => {
                        if current.muted != muted {
                            current.muted = muted;
                            current.mute.want(muted);
                            self.emit_call("", "");
                        }
                    }
                    CallInput::Levels { mic, speaker, .. } => {
                        let id = current.id.clone();
                        let mic = if current.muted { 0 } else { mic };
                        self.emit.emit(&Event::CallLevels {
                            id: &id,
                            mic,
                            speaker,
                        });
                    }
                    CallInput::Speaking { who, .. } => {
                        // One person's call has no tiles to frame.
                        if !current.group {
                            return;
                        }
                        let id = current.id.clone();
                        let people = who.people.iter().map(|who| self.chat_id(who)).collect();
                        self.emit.emit(&Event::CallSpeaking {
                            id: &id,
                            us: who.us,
                            people,
                        });
                    }
                    // Handled above.
                    CallInput::Offer(_)
                    | CallInput::LinkCreated { .. }
                    | CallInput::IncomingTimedOut { .. }
                    | CallInput::Roster { .. }
                    | CallInput::Rung { .. }
                    | CallInput::Reaction { .. }
                    | CallInput::HandRaised { .. }
                    | CallInput::TheirMute { .. }
                    | CallInput::TheirScreen { .. }
                    | CallInput::WaitingRoom { .. } => {}
                }
            }
        }
    }

    /// The call is over: kept in the Calls list, and the window told.
    fn finish_call(&mut self, reason: &str, detail: &str) {
        let Some(current) = self.calls.current.take() else {
            return;
        };
        if let Some(sight) = current.sight.get() {
            sight.close();
        }
        self.calls.remember_ended(&current.id);
        let duration = current
            .answered
            .map_or(0, |answered| (now() - answered).max(0));
        if !current.id.is_empty() && !current.link {
            let result = match (current.answered.is_some(), reason) {
                (true, _) => "answered",
                (false, "declined") => "rejected",
                (false, "cancelled") if current.from_me => "cancelled",
                _ => "missed",
            };
            let call = Call {
                id: current.id.clone(),
                peer: current.peer.clone(),
                from_me: current.from_me,
                ts: current.ts,
                duration,
                video: current.video,
                result: result.to_owned(),
                people: self.a_few(&current),
                ..Call::default()
            };
            let _ = self.store.add_call(&call);
            self.call_in_chat_with(&call, &current.caller, self.people_in(&current), true);
            if let Some(handle) = current.handle.as_ref().filter(|_| call.from_me) {
                self.tell_phone(
                    &call,
                    handle.call_creator(),
                    handle.initial_peer_jid(),
                    &current.asked,
                    reason == "failed",
                );
            }
        }
        let name = self.store.chat_name(&current.peer);
        self.emit.emit(&Event::CallState(CallState {
            id: &current.id,
            peer: &current.peer,
            name,
            from_me: current.from_me,
            video: current.video,
            state: "ended",
            answered: current.answered.unwrap_or(0),
            muted: current.muted,
            they_muted: false,
            they_share: false,
            picture: 0,
            asks: "",
            weak: "",
            hand_raised: false,
            link: current.link,
            reason,
            detail,
            group: current.group,
            participants: Vec::new(),
        }));
        self.emit_calls();
    }

    /// Whom a call was with, when it was with a few people of no group: one
    /// of them alone says too little.
    fn a_few(&self, current: &Current) -> Vec<CallWith> {
        if current.peer.ends_with("@g.us") {
            return Vec::new();
        }
        let mut people: Vec<CallWith> = Vec::new();
        for (who, _) in current.asked.were_in() {
            let id = self.chat_id(who);
            if !self.is_me(&id) && people.iter().all(|one| one.id != id) {
                people.push(CallWith {
                    id,
                    ..CallWith::default()
                });
            }
        }
        if people.len() < 2 {
            people.clear();
        }
        people
    }

    /// How many were in a group's call that ended here; 0 for a person's.
    fn people_in(&self, current: &Current) -> u32 {
        let starter = if current.from_me { ME } else { &current.caller };
        let us = if current.answered.is_some() { ME } else { "" };
        let listed = current
            .asked
            .were_in()
            .map(|(who, was_in)| (self.chat_id(who), was_in));
        super::content::joined(listed, &[starter, us], false)
    }

    /// A group call's people as they are now: in it, ringing, or gone.
    /// The first of them in it answers a group call we made.
    fn roster_changed(&mut self, people: Vec<(Jid, String)>) {
        let mut list: Vec<(String, &'static str)> = Vec::new();
        for (jid, state) in people {
            let id = self.chat_id(&jid);
            if self.is_me(&id) || list.iter().any(|(known, _)| *known == id) {
                continue;
            }
            let Some(current) = self.calls.current.as_mut() else {
                return;
            };
            current.asked.is_now(&jid, &state);
            let seat = current.seats.entry(id.clone()).or_default();
            let is = seat.now(&state);
            if is == "ringing" && seat.rings_till.is_none() {
                seat.rings_till = Some(Instant::now() + RING_FOR);
                current.over_after_ringing(&id, &self.inputs);
            }
            list.push((id, is));
        }
        let Some(current) = self.calls.current.as_mut() else {
            return;
        };
        if current.people == list {
            return;
        }
        // Somebody was added to a person's call, here or by them: from now on
        // it is a group's.
        if !current.group && !current.link {
            log::info!("call: a person's call is a group's now");
            current.group = true;
            current.picture = 0;
            current.upgrade.of_group();
        }
        let before = std::mem::replace(&mut current.people, list);
        let was_in = |id: &String| {
            before
                .iter()
                .any(|(known, state)| known == id && *state == "connected")
        };
        if current.answered.is_some()
            && current
                .people
                .iter()
                .any(|(id, state)| *state == "connected" && !was_in(id))
        {
            log::info!("a group's call: somebody came in, told of our side");
            current.tell_newcomer(self.client.clone(), &self.inputs);
        }
        // Clear raised hands and microphones for participants who left.
        let people = &current.people;
        let here = |id: &String| {
            people
                .iter()
                .any(|(known, state)| known == id && *state == "connected")
        };
        current.raised_hands.retain(here);
        current.silent.retain(here);
        current.sharing.retain(here);
        current.dark.retain(here);
        let sight = current.sight.get();
        for (id, state) in &before {
            if *state == "connected"
                && !here(id)
                && let Some(number) = current.pictures.remove(id)
                && let Some(sight) = sight
            {
                sight.screen.has_left(number);
            }
        }
        current.screens_stand_still();
        let connected = current.connected();
        if let Some(sight) = sight {
            sight.camera.among(connected);
        }
        if connected > 0 && current.answered.is_none() && current.from_me && !current.link {
            current.answered = Some(now());
            current.state = "active";
            if let Some(sight) = sight
                && current.upgrade.is_video()
            {
                sight.camera.answered();
            }
            if current.muted {
                current.tell_muted(&self.inputs);
            }
            self.settle_camera();
            self.follow_group_video();
        }
        self.emit_call("", "");
    }

    /// One of the others shares their screen, or no longer.
    fn their_screen(&mut self, participant: &Jid, shares: bool) {
        let id = self.chat_id(participant);
        // Ours is told of, too.
        if self.is_me(&id) {
            return;
        }
        let Some(current) = self.calls.current.as_mut() else {
            return;
        };
        let changed = if shares {
            current.sharing.insert(id)
        } else {
            current.sharing.remove(&id)
        };
        if changed {
            log::info!(
                "call: their screen: {}",
                if shares { "shared" } else { "not shared" }
            );
            current.screens_stand_still();
            self.emit_call("", "");
        }
    }

    /// One of a group's people says whether their camera is on.
    pub(super) fn group_camera(&mut self, from: &Jid, state: VideoState) {
        let Some(on) = camera_on(state) else {
            return;
        };
        let id = self.chat_id(from);
        if self.is_me(&id) {
            return;
        }
        if let Some(current) = self.calls.current.as_mut() {
            let changed = if on {
                current.dark.remove(&id)
            } else {
                current.dark.insert(id)
            };
            if changed {
                self.emit_call("", "");
            }
        }
    }

    pub(super) fn emit_call(&self, reason: &str, detail: &str) {
        let Some(current) = &self.calls.current else {
            return;
        };
        let name = self.store.chat_name(&current.peer);
        let participants = current
            .people
            .iter()
            .map(|(id, state)| CallPerson {
                id: id.clone(),
                name: self.store.chat_name(id),
                state,
                hand_raised: current.raised_hands.contains(id),
                muted: current.silent.contains(id),
                shares: current.sharing.contains(id),
                picture: current
                    .pictures
                    .get(id)
                    .filter(|_| *state == "connected" && !current.dark.contains(id))
                    .copied()
                    .unwrap_or(0),
            })
            .collect();
        self.emit.emit(&Event::CallState(CallState {
            id: &current.id,
            peer: &current.peer,
            name,
            from_me: current.from_me,
            // As it is now: a video call that became a voice call is one,
            // though the list of calls has it as it was.
            video: current.upgrade.is_video(),
            state: current.state,
            answered: current.answered.unwrap_or(0),
            muted: current.muted,
            they_muted: !current.group && !current.silent.is_empty(),
            they_share: !current.group && !current.sharing.is_empty(),
            picture: current.picture,
            asks: current.upgrade.asks(),
            weak: if current.upgrade.is_video() {
                current.weak
            } else {
                ""
            },
            hand_raised: current.hand_raised,
            link: current.link,
            reason,
            detail,
            group: current.group,
            participants,
        }));
    }
}

/// A call link's address as WhatsApp shares it: a voice link's is
/// `/voice/` (the library writes `/audio/`, which WhatsApp's page doesn't
/// open).
fn link_url(token: &str, media: CallLinkMedia) -> String {
    let kind = if media == CallLinkMedia::Video {
        "video"
    } else {
        "voice"
    };
    format!("https://call.whatsapp.com/{kind}/{token}")
}

/// A link's token: its address's last part (without `?…` or `#…`), or the
/// text itself when it is only a token.
fn link_token(url: &str) -> &str {
    let url = url.trim();
    let path = url.split(['?', '#']).next().unwrap_or(url);
    path.trim_end_matches('/')
        .rsplit('/')
        .next()
        .unwrap_or(path)
}

/// Where a call is declined. A group's is with WhatsApp's call service, under
/// the call's own address, as answering it is: whoever it was offered by has
/// no say in who else rings.
fn declined_to(call: &IncomingCall) -> Jid {
    if call.group.is_some() {
        Jid::new(call.action.call_id(), Server::Call)
    } else {
        call.from.clone()
    }
}

/// Says no to a call, for all of our devices.
async fn decline(client: &Client, call: &IncomingCall) {
    let what = if call.group.is_some() {
        "a group's call"
    } else {
        "a call"
    };
    let to = declined_to(call);
    let told = if to == call.from {
        client.voip().reject(call).await
    } else {
        log::info!("{what} was offered by somebody, not by the call's own address");
        client
            .voip()
            .reject_call(call.action.call_id(), &to, call.action.call_creator())
            .await
    };
    match told {
        Ok(()) => log::info!("{what} declined"),
        // The phone rings on.
        Err(error) => log::warn!("{what} not declined: {error}"),
    }
}

/// A call link's kind, as the app names it.
fn link_media(media: &str) -> (&'static str, CallLinkMedia) {
    if media == "video" {
        ("video", CallLinkMedia::Video)
    } else {
        ("audio", CallLinkMedia::Audio)
    }
}

/// Switches a call's devices, off the engine's thread (they take a moment to open).
fn switch_devices(devices: Arc<Mutex<Devices>>, mic: Wanted, speaker: Wanted) {
    tokio::task::spawn_blocking(move || {
        let mut devices = devices
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        if let Err(error) = devices.switch(&mic, &speaker) {
            log::warn!("call: devices not switched: {error}");
        }
    });
}

/// What a call's sound tells of it while it lasts.
struct Sound {
    speaker: async_channel::Sender<Vec<i16>>,
    heard: Arc<AtomicI32>,
    mic_level: Arc<AtomicU8>,
    speaker_level: Arc<AtomicU8>,
    gone: Arc<call_audio::Gone>,
    talk: Arc<Talk>,
}

impl Sound {
    fn of(audio: &call_audio::Opened) -> Self {
        Self {
            speaker: audio.speaker.clone(),
            heard: audio.heard.clone(),
            mic_level: audio.mic_level.clone(),
            speaker_level: audio.speaker_level.clone(),
            gone: audio.gone.clone(),
            talk: Arc::default(),
        }
    }
}

/// Follows a call while it lasts: its phase, its ending, group reactions,
/// raised hands, waiting room updates, audio levels, a video call's pictures
/// (`sight`: whether their camera is on, and how ours gets there), and peer
/// Opus-in-MLow fallback frames (both 1:1 and per-sender group calls).
fn watch(
    handle: &CallHandle,
    generation: u64,
    inputs: &mpsc::UnboundedSender<Input>,
    sound: Sound,
    sight: Sights,
) {
    let Sound {
        speaker,
        heard,
        mic_level,
        speaker_level,
        gone,
        talk,
    } = sound;
    let shown = sight.clone();
    if let Some(mut events) = handle.take_events() {
        let inputs = inputs.clone();
        let ended = handle.clone();
        let fallback = fallback_decoder(speaker);
        tokio::spawn(async move {
            let mut trouble: Option<String> = None;
            let mut last_silent_notice: Option<Instant> = None;
            let mut last_stalled_notice: Option<Instant> = None;
            let mut reports = Reports::default();
            let mut hears = Hears::default();
            let mut note = |event: CallEvent, trouble: &mut Option<String>| match event {
                CallEvent::ForeignAudio(payload) => {
                    if let Some(fallback) = &fallback {
                        let _ = fallback.try_send((String::new(), payload.to_vec()));
                    }
                }
                CallEvent::ForeignGroupAudio(frame) => {
                    if let Some(fallback) = &fallback {
                        let key = frame
                            .device
                            .as_ref()
                            .or(frame.sender.as_ref())
                            .map(ToString::to_string)
                            .or_else(|| frame.pid.map(|pid| pid.to_string()))
                            .unwrap_or_default();
                        let _ = fallback.try_send((key, frame.data.to_vec()));
                    }
                }
                CallEvent::Reaction {
                    participant,
                    emoji,
                    removed,
                    ..
                } => {
                    let _ = inputs.send(Input::Call(CallInput::Reaction {
                        generation,
                        participant,
                        emoji,
                        removed,
                    }));
                }
                CallEvent::HandRaised {
                    participant,
                    raised,
                } => {
                    let _ = inputs.send(Input::Call(CallInput::HandRaised {
                        generation,
                        participant,
                        raised,
                    }));
                }
                CallEvent::PeerMuteChanged { participant, muted } => {
                    let _ = inputs.send(Input::Call(CallInput::TheirMute {
                        generation,
                        participant,
                        muted,
                    }));
                }
                CallEvent::ScreenShareChanged {
                    participant,
                    screen_share,
                } => {
                    let _ = inputs.send(Input::Call(CallInput::TheirScreen {
                        generation,
                        participant,
                        shares: screen_share.state == ScreenShareState::Started,
                    }));
                }
                CallEvent::WaitingRoomUpdated(room) => {
                    let users = room.users.into_iter().map(|u| (u.jid, u.state)).collect();
                    let _ = inputs.send(Input::Call(CallInput::WaitingRoom {
                        generation,
                        enabled: room.enabled,
                        is_admin: room.is_admin,
                        users,
                    }));
                }
                CallEvent::WaitingRoomHeartbeatFailed => {
                    let _ = inputs.send(Input::Call(CallInput::Notice {
                        generation,
                        notice: "waiting_room_failed",
                    }));
                }
                CallEvent::AudioSilent {
                    rtp_received,
                    dominant_reason,
                    ..
                } => {
                    log::warn!(
                        "call: {rtp_received} pieces came and gave no sound: {dominant_reason:?}"
                    );
                    if silence_tells(dominant_reason, sight.get().is_some())
                        && last_silent_notice.is_none_or(|at| at.elapsed() >= NOTICE_COOLDOWN)
                    {
                        last_silent_notice = Some(Instant::now());
                        let _ = inputs.send(Input::Call(CallInput::Notice {
                            generation,
                            notice: "audio_silent",
                        }));
                    }
                }
                CallEvent::AudioReceptionStalled { .. } => {
                    if last_stalled_notice.is_none_or(|at| at.elapsed() >= NOTICE_COOLDOWN) {
                        last_stalled_notice = Some(Instant::now());
                        let _ = inputs.send(Input::Call(CallInput::Notice {
                            generation,
                            notice: "audio_stalled",
                        }));
                    }
                }
                CallEvent::AudioCodecSwitched { from, to, .. } => {
                    log::info!("call: the other side's sound is {to:?}, not {from:?}");
                }
                CallEvent::PeerVideoStateChanged {
                    source,
                    state,
                    upgrade_token,
                    ..
                } => {
                    if let Some(sight) = sight.get() {
                        sight.screen.camera_is(state);
                    }
                    let _ = inputs.send(Input::Call(CallInput::TheirVideo {
                        generation,
                        from: source,
                        state,
                        token: upgrade_token,
                    }));
                }
                CallEvent::VideoKeyframeNeeded => {
                    if let Some(sight) = sight.get() {
                        sight.camera.alone_asked();
                    }
                }
                CallEvent::RtcpReceived {
                    sender_ssrc,
                    reports_audio,
                    reports_video,
                    report_blocks,
                    ..
                } => {
                    let group = ended.group_state().is_some();
                    let now = Instant::now();
                    if group {
                        hears.said(sender_ssrc, reports_audio, reports_video, now);
                    }
                    let lost = report_blocks
                        .iter()
                        .map(|report| report.fraction_lost)
                        .max()
                        .filter(|_| reports_video || !group)
                        .map(|lost| {
                            if group {
                                reports.lowest(sender_ssrc, lost, now)
                            } else {
                                lost
                            }
                        });
                    if let (Some(sight), Some(lost)) = (sight.get(), lost) {
                        sight.health.reported(lost, now);
                        if reports_video {
                            sight.camera.lost(lost);
                        }
                    }
                }
                CallEvent::OutboundMediaDropped {
                    video_access_units: 1..,
                    ..
                } => {
                    if let Some(sight) = sight.get() {
                        sight.camera.dropped();
                    }
                }
                // The key a group's sound goes under, or who is in it: without
                // them some hear nothing of us.
                CallEvent::GroupControlRejected { control } => {
                    log::warn!("a group's call: its {control:?} not taken");
                }
                CallEvent::GroupRekeyFailed => {
                    log::warn!("a group's call: our key didn't reach everybody");
                }
                CallEvent::MediaSetupFailed(error) => *trouble = Some(error),
                CallEvent::RelayAllocateFailed(code) => {
                    *trouble = Some(format!("the call's relay refused it ({code})"));
                }
                CallEvent::RelayAllocateTimedOut => {
                    *trouble = Some("the call's relay didn't answer".into());
                }
                CallEvent::RelayReconnectTimedOut => {
                    *trouble = Some("the connection was lost".into());
                }
                _ => {}
            };
            loop {
                tokio::select! {
                    biased;
                    event = events.recv() => match event {
                        Ok(event) => note(event, &mut trouble),
                        Err(_) => break,
                    },
                    () = ended.wait_ended() => {
                        while let Ok(event) = events.try_recv() {
                            note(event, &mut trouble);
                        }
                        break;
                    }
                }
            }
            // Sent here, once every event is read: what went wrong comes with it.
            let _ = inputs.send(Input::Call(CallInput::Ended {
                generation,
                trouble,
            }));
        });
    } else {
        let inputs = inputs.clone();
        let ended = handle.clone();
        tokio::spawn(async move {
            ended.wait_ended().await;
            let _ = inputs.send(Input::Call(CallInput::Ended {
                generation,
                trouble: None,
            }));
        });
    }
    let inputs = inputs.clone();
    let handle = handle.clone();
    tokio::spawn(async move {
        let mut last = "";
        let mut last_roster: Vec<(Jid, String)> = Vec::new();
        let mut last_video = None;
        let mut last_levels = (0u8, 0u8);
        let mut last_speaking = Speaking::default();
        let mut last_weak = "";
        let mut last_holes = 0;
        let mut counted = Instant::now();
        let mut answered: Option<Instant> = None;
        let mut silence_checked = false;
        loop {
            tokio::select! {
                () = handle.wait_ended() => break,
                () = tokio::time::sleep(Duration::from_millis(120)) => {}
            }
            // A group call's people, as the server's roster has them, and
            // whether they have it with video.
            let mut numbers: Vec<(Jid, Jid)> = Vec::new();
            let (roster, video): (Vec<(Jid, String)>, _) = handle
                .group_state()
                .and_then(|state| state.snapshot().cloned())
                .map(|update| {
                    let video = match update.media.as_str() {
                        "video" => Some(true),
                        "audio" => Some(false),
                        _ => None,
                    };
                    let people = update
                        .participants
                        .into_iter()
                        .map(|person| {
                            if let Some(pn) = person.pn {
                                numbers.push((person.jid.clone(), pn));
                            }
                            (person.jid, person.state.unwrap_or_default())
                        })
                        .collect();
                    (people, video)
                })
                .unwrap_or_default();
            if let Some(video) = video.filter(|_| video != last_video) {
                last_video = Some(video);
                let _ = inputs.send(Input::Call(CallInput::WithVideo { generation, video }));
            }
            if roster != last_roster {
                last_roster.clone_from(&roster);
                log::info!(
                    "a group's call: its people are {}",
                    roster
                        .iter()
                        .map(|(_, state)| state.chars().take(16).collect::<String>())
                        .collect::<Vec<_>>()
                        .join(", ")
                );
                // Whose number is whose first: two taken for one person would
                // have one tile.
                if !numbers.is_empty() {
                    let _ = inputs.send(Input::AliasesResolved(numbers));
                }
                let _ = inputs.send(Input::Call(CallInput::Roster {
                    generation,
                    people: roster,
                }));
            }
            let (mic, speaker) = gone.take();
            if mic || speaker {
                let _ = inputs.send(Input::Call(CallInput::DeviceGone {
                    generation,
                    mic,
                    speaker,
                }));
            }
            let phase = phase_with(handle.phase(), &last_roster);
            if phase != last {
                last = phase;
                let _ = inputs.send(Input::Call(CallInput::Phase { generation, phase }));
            }
            if phase == "active" {
                let since = *answered.get_or_insert_with(Instant::now);
                if !silence_checked && since.elapsed() >= SILENCE_CHECK {
                    silence_checked = true;
                    if heard.load(Ordering::Relaxed) == 0 {
                        let _ = inputs.send(Input::Call(CallInput::Notice {
                            generation,
                            notice: "mic_silent",
                        }));
                    }
                }
                let weak = Why::name(shown.get().and_then(|sight| {
                    let now = Instant::now();
                    if now >= counted + Duration::from_secs(1) {
                        counted = now;
                        // Holes in their picture nothing filled: it can look
                        // broken without the decoder saying so.
                        let holes = handle.media_stats().video_gaps_skipped;
                        if holes > last_holes {
                            sight.health.frame_lost(now);
                        }
                        last_holes = holes;
                    }
                    sight.health.why(now)
                }));
                if weak != last_weak {
                    last_weak = weak;
                    log::info!(
                        "a call's connection: {}",
                        if weak.is_empty() { "fine" } else { weak }
                    );
                    let _ = inputs.send(Input::Call(CallInput::Weak {
                        generation,
                        why: weak,
                    }));
                }
                let levels = (
                    mic_level.swap(0, Ordering::Relaxed),
                    speaker_level.swap(0, Ordering::Relaxed),
                );
                if levels != last_levels {
                    last_levels = levels;
                    let _ = inputs.send(Input::Call(CallInput::Levels {
                        generation,
                        mic: levels.0,
                        speaker: levels.1,
                    }));
                }
                let now = Instant::now();
                talk.heard(None, levels.0, now);
                let who = talk.speaking(now);
                if who != last_speaking {
                    last_speaking.clone_from(&who);
                    let _ = inputs.send(Input::Call(CallInput::Speaking { generation, who }));
                }
            }
        }
        if let Some(sight) = shown.get() {
            sight.screen.close();
        }
        // How its sound went: what a call without any is told apart by. And
        // its picture: how much was lost on the way, and what became of it.
        let sound = handle.media_stats();
        if shown.get().is_some() {
            log::info!(
                "a call's picture: {} pieces came, {} were lost, {} mended, {} holes left; {} frames thrown away for want of time, one that stands alone asked for {} times",
                sound.video_rtp_received,
                sound.video_rtp_lost,
                sound.video_fec_recovered,
                sound.video_gaps_skipped,
                sound.video_sink_dropped,
                sound.peer_keyframe_requests
            );
        }
        log::info!(
            "a call's sound: {} pieces came ({} inside the picture), {} heard, {} lost, {} of another kind (last {}), {} not opened; {} of ours not sent",
            sound.rtp_received,
            sound.piggybacked_audio_received,
            sound.audio_produced(),
            sound.audio_frames_concealed + sound.mlow_off_point_dropped,
            sound.rtp_payload_type_unexpected,
            sound.last_unexpected_payload_type,
            sound.srtp_unprotect_failed,
            sound.outbound_frames_without_encoder
        );
    });
}

/// What a group's people last said was lost of ours, each by the source
/// theirs comes from.
#[derive(Default)]
struct Reports(Vec<(u32, u8, Instant)>);

impl Reports {
    /// The least of what they lost: what everyone loses is lost on our way,
    /// the rest on theirs, and ours isn't made worse for all because of one.
    fn lowest(&mut self, from: u32, lost: u8, now: Instant) -> u8 {
        self.0
            .retain(|(who, _, at)| *who != from && now < *at + REPORT_HOLDS);
        self.0.push((from, lost, now));
        self.0
            .iter()
            .map(|(_, lost, _)| *lost)
            .min()
            .unwrap_or(lost)
    }
}

/// Whether each of a group's people gets our sound and picture, by what their
/// phones report: for the log, where one who doesn't shows nowhere else.
#[derive(Default)]
struct Hears(Vec<Hearer>);

struct Hearer {
    from: u32,
    heard: Instant,
    told: Instant,
    /// Reports since it was last told, and those with our sound, our picture.
    reports: (u32, u32, u32),
}

impl Hears {
    const TOLD_EVERY: Duration = Duration::from_secs(10);

    fn said(&mut self, from: u32, sound: bool, picture: bool, now: Instant) {
        let at = match self.0.iter().position(|one| one.from == from) {
            Some(at) => at,
            // Two sources each, for as many as a call has.
            None if self.0.len() >= 64 => return,
            None => {
                self.0.push(Hearer {
                    from,
                    heard: now,
                    told: now,
                    reports: (0, 0, 0),
                });
                self.0.len() - 1
            }
        };
        let one = &mut self.0[at];
        // Away meanwhile: begins anew.
        if now >= one.heard + Self::TOLD_EVERY {
            one.told = now;
            one.reports = (0, 0, 0);
        }
        one.heard = now;
        one.reports.0 += 1;
        one.reports.1 += u32::from(sound);
        one.reports.2 += u32::from(picture);
        if now >= one.told + Self::TOLD_EVERY {
            let (all, sound, picture) = one.reports;
            log::info!(
                "a group's call: source {at} reported {all} times, {sound} of our sound, {picture} of our picture"
            );
            one.told = now;
            one.reports = (0, 0, 0);
        }
    }
}

/// What a call begins with, as its [`Current`] keeps it.
fn sights(sight: Option<Sight>) -> Sights {
    Arc::new(sight.map_or_else(OnceLock::new, OnceLock::from))
}

/// Whether sound that comes and isn't heard is worth telling. In a video call
/// the pieces that mend the picture count as sound too: with nobody speaking,
/// those alone look like sound of a kind we don't know.
fn silence_tells(reason: MediaSilenceReason, video: bool) -> bool {
    !(video && reason == MediaSilenceReason::UnexpectedPayloadType)
}

/// Decodes the Opus some phones send inside MLow, onto the speaker, keeping
/// one stateful decoder per sender so group calls don't corrupt decoder state.
/// None when no decoder could be made (the call goes on without that sound).
fn fallback_decoder(
    speaker: async_channel::Sender<Vec<i16>>,
) -> Option<async_channel::Sender<(String, Vec<u8>)>> {
    // Verify at least one decoder can be created before starting the thread.
    let first = whatsapp_rust::voip::audio::WaOpusDecoder::new()
        .inspect_err(|error| log::warn!("call: no Opus decoder: {error}"))
        .ok()?;
    let (payloads, received) = async_channel::bounded::<(String, Vec<u8>)>(16);
    std::thread::Builder::new()
        .name("call opus".into())
        .spawn(move || {
            let mut decoders: HashMap<String, whatsapp_rust::voip::audio::WaOpusDecoder> =
                HashMap::new();
            decoders.insert(String::new(), first);
            while let Ok((sender, payload)) = received.recv_blocking() {
                if !decoders.contains_key(&sender) {
                    if decoders.len() >= 64 {
                        continue;
                    }
                    match whatsapp_rust::voip::audio::WaOpusDecoder::new() {
                        Ok(dec) => {
                            decoders.insert(sender.clone(), dec);
                        }
                        Err(error) => {
                            log::warn!("call: no Opus decoder for {sender}: {error}");
                            continue;
                        }
                    }
                }
                if let Some(decoder) = decoders.get_mut(&sender)
                    && let Ok(sound) = decoder.decode_mlow_escape(&payload)
                {
                    let _ = speaker.try_send(sound.to_vec());
                }
            }
        })
        .ok()?;
    Some(payloads)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn links_are_written_as_whatsapp_shares_them() {
        assert_eq!(
            link_url("NnKN", CallLinkMedia::Audio),
            "https://call.whatsapp.com/voice/NnKN"
        );
        assert_eq!(
            link_url("abc", CallLinkMedia::Video),
            "https://call.whatsapp.com/video/abc"
        );
        assert_eq!(link_token("https://call.whatsapp.com/voice/NnKN"), "NnKN");
        assert_eq!(
            link_token("https://call.whatsapp.com/audio/NnKN?x=1"),
            "NnKN"
        );
        assert_eq!(link_token("NnKN"), "NnKN");
    }

    #[test]
    fn a_groups_call_goes_under_the_group_not_the_calls_own_address() {
        let offer = Offered {
            peer: "1@g.us".into(),
            caller: "2@s.whatsapp.net".into(),
            from_me: false,
            video: true,
            ts: 100,
        };
        // Answered on the phone two minutes in: the offer said whose it is.
        assert_eq!(
            place_of(Some(offer.clone()), "AB@call", 220),
            Some(offer.clone())
        );
        // Not known here, or filed wrong before: nowhere.
        assert_eq!(place_of(None, "AB@call", 220), None);
        let wrong = Offered {
            peer: "AB@call".into(),
            ..offer
        };
        assert_eq!(place_of(Some(wrong), "AB@call", 220), None);
        // A person's says who.
        let person = place_of(None, "2@s.whatsapp.net", 220).unwrap();
        assert_eq!((person.peer.as_str(), person.ts), ("2@s.whatsapp.net", 220));
    }

    /// An engine over an empty archive, and what it tells the window.
    fn engine() -> (Engine, Arc<Mutex<Vec<serde_json::Value>>>) {
        let told = Arc::new(Mutex::new(Vec::new()));
        let heard = Arc::clone(&told);
        let emit = crate::engine::Emitter::new(move |json| {
            let event = serde_json::from_str(json).unwrap();
            heard.lock().unwrap().push(event);
        });
        let store = crate::store::Store::open(std::path::Path::new(":memory:")).unwrap();
        // Whatever comes later of its own accord isn't looked at.
        let (inputs, _) = mpsc::unbounded_channel();
        let (urgent, _) = mpsc::unbounded_channel();
        let key = crate::vault::DbKey::for_tests(7);
        let mut engine = Engine::new(std::env::temp_dir(), key, store, emit, inputs, urgent);
        engine.me = Some(US.to_owned());
        (engine, told)
    }

    const US: &str = "9@s.whatsapp.net";
    const GROUP: &str = "1@g.us";
    const CALLER: &str = "2@s.whatsapp.net";

    fn at(seconds: i64) -> whatsapp_rust::wacore::time::Timestamp {
        whatsapp_rust::wacore::time::from_millis(seconds * 1000).unwrap()
    }

    /// A group's video call, offered at 1000 by CALLER.
    fn offer() -> IncomingCall {
        IncomingCall::builder()
            .from("AB@call".parse().unwrap())
            .stanza_id("S".to_owned())
            .timestamp(at(1_000))
            .offline(false)
            .action(CallAction::Offer {
                call_id: "AB".into(),
                call_creator: CALLER.parse().unwrap(),
                caller_pn: None,
                caller_country_code: None,
                device_class: None,
                joinable: true,
                is_video: true,
                audio: Vec::new(),
                group_jid: Some(GROUP.parse().unwrap()),
            })
            .build()
    }

    #[test]
    fn who_rings_us_into_a_call_isnt_taken_for_who_began_it() {
        let (mut engine, _told) = engine();
        let began: Jid = "22@lid".parse().unwrap();
        let rings: Jid = "33@lid".parse().unwrap();
        engine.learn_alias(&began, &CALLER.parse().unwrap());
        let mut call = offer();
        call.from = rings.clone();
        if let CallAction::Offer {
            call_creator,
            caller_pn,
            ..
        } = &mut call.action
        {
            *call_creator = began.clone();
            *caller_pn = Some("3@s.whatsapp.net".parse().unwrap());
        }
        let offered = engine.offer_came(&call).unwrap();
        assert_eq!(offered.caller, CALLER);
        assert_eq!(engine.chat_id(&began), CALLER);
        assert_eq!(engine.chat_id(&rings), "3@s.whatsapp.net");
    }

    /// The message CALLER sends of it, or (`edits`) how it went, later.
    fn call_message(
        engine: &mut Engine,
        id: &str,
        edits: Option<&str>,
        call: wa::message::CallLogMessage,
    ) {
        use whatsapp_rust::waproto::protobuf::MessageField;
        let mut message = wa::Message::default();
        message.call_log_messsage = MessageField::some(call);
        if let Some(original) = edits {
            let mut key = wa::MessageKey::default();
            key.id = Some(original.to_owned());
            let mut protocol = wa::message::ProtocolMessage::default();
            protocol.r#type = Some(wa::message::protocol_message::Type::MESSAGE_EDIT);
            protocol.key = MessageField::some(key);
            protocol.edited_message = MessageField::some(message);
            message = wa::Message::default();
            message.protocol_message = MessageField::some(protocol);
        }
        let mut info = whatsapp_rust::types::message::MessageInfo::default();
        info.id = id.into();
        info.source.chat = GROUP.parse().unwrap();
        info.source.sender = CALLER.parse().unwrap();
        info.source.is_group = true;
        info.timestamp = at(1_002);
        engine.ingest(&message, &info).unwrap();
    }

    fn missed_so_far() -> wa::message::CallLogMessage {
        let mut call = wa::message::CallLogMessage::default();
        call.is_video = Some(true);
        call.call_outcome = Some(wa::message::call_log_message::CallOutcome::MISSED);
        call
    }

    /// Nine minutes, six people, us among them.
    fn how_it_went() -> wa::message::CallLogMessage {
        use wa::message::call_log_message::{CallOutcome, CallParticipant};
        let mut call = missed_so_far();
        call.call_outcome = Some(CallOutcome::CONNECTED);
        call.duration_secs = Some(540);
        for id in [CALLER, US, "3@lid", "4@lid", "5@lid", "6@lid"] {
            let mut person = CallParticipant::default();
            person.jid = Some(id.to_owned());
            person.call_outcome = Some(CallOutcome::CONNECTED);
            call.participants.push(person);
        }
        call
    }

    /// The other four in it, as the phone's history lists them.
    fn others() -> Vec<wa::call_log_record::ParticipantInfo> {
        ["3@lid", "4@lid", "5@lid", "6@lid"]
            .map(|id| {
                let mut person = wa::call_log_record::ParticipantInfo::default();
                person.user_jid = Some(id.to_owned());
                person.call_result = Some(wa::call_log_record::CallResult::CONNECTED);
                person
            })
            .into()
    }

    #[tokio::test]
    async fn the_phones_history_counts_us_in_a_call_we_answered() {
        use wa::call_log_record::CallResult;
        let (engine, _) = engine();
        let mut record = wa::CallLogRecord::default();
        record.participants = others();
        for (result, people) in [
            (CallResult::CONNECTED, 6),
            (CallResult::ACCEPTEDELSEWHERE, 6),
            (CallResult::MISSED, 5),
            (CallResult::ONGOING, 5),
        ] {
            record.call_result = Some(result);
            assert_eq!(engine.people_in_record(&record, CALLER), people);
        }
        // Listed or not, we count once.
        record.participants[0].user_jid = Some(US.to_owned());
        record.call_result = Some(CallResult::CONNECTED);
        assert_eq!(engine.people_in_record(&record, CALLER), 5);
    }

    fn answered_on_the_phone(engine: &mut Engine) {
        engine.call_ended_elsewhere(&CallEndedElsewhere::new(
            "AB@call".parse().unwrap(),
            "AB".into(),
            at(1_120),
            ElsewhereOutcome::Accepted,
        ));
    }

    /// The group's only bubble: its id, missed or not, length and people.
    fn bubble(engine: &Engine) -> (String, String, String, u32, u32) {
        let messages = engine.store.messages(GROUP, 10).unwrap();
        assert_eq!(messages.len(), 1, "one bubble for one call");
        let call = messages[0].clone();
        assert_eq!(call.sender, CALLER);
        (call.id, call.caption, call.text, call.duration, call.width)
    }

    fn is(
        id: &str,
        missed: &str,
        text: &str,
        duration: u32,
        width: u32,
    ) -> (String, String, String, u32, u32) {
        (id.into(), missed.into(), text.into(), duration, width)
    }

    #[tokio::test]
    async fn a_missed_call_written_about_stays_answered_whoever_writes_next() {
        let (engine, told) = engine();
        let now = crate::engine::now();
        use crate::store::Call;
        let missed = |id: &str, peer: &str, ago: i64| Call {
            id: id.into(),
            peer: peer.into(),
            ts: now - ago,
            result: "missed".into(),
            ..Call::default()
        };
        let with = |id: &str| crate::store::CallWith {
            id: id.into(),
            ..Default::default()
        };
        let several = Call {
            people: ["3@s", "4@s"].map(with).into(),
            ..missed("several", "3@s", 500)
        };
        for call in [
            missed("theirs", CALLER, 500),
            several,
            missed("before", "5@s", 500),
            missed("long ago", "6@s", 30 * 24 * 60 * 60),
        ] {
            engine.store.add_call(&call).unwrap();
        }
        let said = |chat: &str, id: &str, from_me: bool, ago: i64| {
            let message = crate::store::Message {
                kind: "text".into(),
                id: id.into(),
                chat: chat.into(),
                text: "I'll call you later".into(),
                from_me,
                ts: now - ago,
                ..Default::default()
            };
            engine.store.add_message(&message).unwrap();
        };
        // We wrote, and then they did: we answered all the same.
        said(CALLER, "a", true, 300);
        said(CALLER, "b", false, 200);
        // To one of a few people; before the call; and about one too old.
        said("3@s", "c", true, 300);
        said("5@s", "d", true, 700);
        said("6@s", "e", true, 300);
        engine.emit_calls();
        let told = told.lock().unwrap();
        let calls = told.iter().rev().find(|event| event["type"] == "calls");
        assert_eq!(
            calls.unwrap()["written"],
            serde_json::json!({ CALLER: now - 300 })
        );
    }

    #[tokio::test]
    async fn a_groups_call_answered_on_the_phone_is_not_missed_here() {
        let (mut engine, told) = engine();
        engine.call_signal(&offer());
        call_message(&mut engine, "3EB0", None, missed_so_far());
        assert_eq!(
            bubble(&engine),
            is("3EB0", "missed", "📹 Missed video call", 0, 0)
        );
        // Two minutes in, when it no longer rings here.
        answered_on_the_phone(&mut engine);
        assert_eq!(bubble(&engine), is("3EB0", "", "📹 Video call", 0, 0));
        let calls = engine.store.calls(10).unwrap();
        assert_eq!(calls.len(), 1);
        assert_eq!(
            (calls[0].peer.as_str(), calls[0].ts, calls[0].video),
            (GROUP, 1_000, true)
        );
        assert_eq!(calls[0].result, "answered");
        assert!(engine.store.messages("AB@call", 10).unwrap().is_empty());
        // It is over: the caller's message says how it went.
        call_message(&mut engine, "3EB1", Some("3EB0"), how_it_went());
        let over = is("3EB0", "", "📹 Video call (9:00)", 540, 6);
        assert_eq!(bubble(&engine), over);
        // The window was told so.
        let told = told.lock().unwrap();
        let last = told
            .iter()
            .rev()
            .find(|event| event["type"] == "message")
            .unwrap();
        assert_eq!(last["message"]["id"], "3EB0");
        assert_eq!(last["message"]["duration"], 540);
        assert_eq!(last["message"]["width"], 6);
    }

    #[tokio::test]
    async fn a_call_has_one_bubble_whatever_tells_of_it_first() {
        // The line written here first, then the caller's message.
        let (mut engine, told) = engine();
        engine.call_signal(&offer());
        answered_on_the_phone(&mut engine);
        assert_eq!(bubble(&engine), is("call-AB", "", "📹 Video call", 0, 0));
        call_message(&mut engine, "3EB0", None, missed_so_far());
        assert_eq!(bubble(&engine), is("3EB0", "", "📹 Video call", 0, 0));
        let gone = told
            .lock()
            .unwrap()
            .iter()
            .any(|event| event["type"] == "expired" && event["ids"][0] == "call-AB");
        assert!(gone, "the line goes from the window too");
        // Sent again rather than edited.
        call_message(&mut engine, "3EB0", None, how_it_went());
        let over = is("3EB0", "", "📹 Video call (9:00)", 540, 6);
        assert_eq!(bubble(&engine), over);
        // And the phone's history of it, of the same bubble.
        let mut record = wa::CallLogRecord::default();
        record.call_result = Some(wa::call_log_record::CallResult::CONNECTED);
        record.group_jid = Some(GROUP.to_owned());
        record.is_video = Some(true);
        // It says later when it began, and lists everyone but us.
        record.start_time = Some(1_070);
        record.duration = Some(530);
        record.participants = others();
        let caller: Jid = CALLER.parse().unwrap();
        engine.call_logged(Some("AB"), Some(&caller), Some(false), &record, false);
        assert_eq!(bubble(&engine), over);
    }

    /// CALLER's call with these, as the phone's history has it.
    fn record_with(people: &[&str]) -> wa::CallLogRecord {
        let mut record = wa::CallLogRecord::default();
        record.call_result = Some(wa::call_log_record::CallResult::CONNECTED);
        record.start_time = Some(1_000);
        record.participants = people
            .iter()
            .map(|id| {
                let mut person = wa::call_log_record::ParticipantInfo::default();
                person.user_jid = Some((*id).to_owned());
                person
            })
            .collect();
        record
    }

    #[tokio::test]
    async fn a_few_peoples_call_names_them_all() {
        let (mut engine, _) = engine();
        let caller: Jid = CALLER.parse().unwrap();
        let mut people = |id: &str, from_me: bool, record: &wa::CallLogRecord| {
            engine.call_logged(Some(id), Some(&caller), Some(from_me), record, false);
            let call = engine.store.call(id).unwrap();
            let ids: Vec<_> = call.people.into_iter().map(|one| one.id).collect();
            (call.peer, ids)
        };
        let three = record_with(&["3@lid", CALLER, US, "4@lid"]);
        assert_eq!(
            people("theirs", false, &three),
            (
                CALLER.to_owned(),
                [CALLER, "3@lid", "4@lid"].map(str::to_owned).into()
            )
        );
        assert_eq!(
            people("ours", true, &three),
            (
                "3@lid".to_owned(),
                ["3@lid", CALLER, "4@lid"].map(str::to_owned).into()
            )
        );
        // One person's, and a group's: as ever.
        let mut one = record_with(&[CALLER]);
        assert_eq!(people("one", false, &one), (CALLER.to_owned(), vec![]));
        one = three;
        one.group_jid = Some(GROUP.to_owned());
        assert_eq!(people("group", false, &one), (GROUP.to_owned(), vec![]));
    }

    #[tokio::test]
    async fn what_we_told_of_our_call_comes_back_and_changes_nothing() {
        use crate::engine::call_record::{record_of, result_of};
        let (mut engine, _) = engine();
        let (us, called): (Jid, Jid) = (US.parse().unwrap(), CALLER.parse().unwrap());
        for (id, result, duration, failed) in [
            ("ANSWERED", "answered", 20, false),
            ("CANCELLED", "cancelled", 0, false),
            ("FAILED", "missed", 0, true),
        ] {
            let call = Call {
                id: id.to_owned(),
                peer: CALLER.to_owned(),
                from_me: true,
                ts: 1_000,
                duration,
                video: true,
                result: result.to_owned(),
                ..Call::default()
            };
            engine.store.add_call(&call).unwrap();
            engine.call_in_chat_with(&call, "", 0, true);
            let shown = |engine: &Engine| {
                let call = engine.store.call(id).unwrap();
                let bubble = engine.store.message(CALLER, &format!("call-{id}")).unwrap();
                (
                    (call.peer, call.from_me, call.duration, call.result),
                    (bubble.text, bubble.caption, bubble.from_me, bubble.duration),
                )
            };
            let before = shown(&engine);
            let went = result_of(&call, failed);
            let record = record_of(&call, &us, went, &[(called.clone(), went)]);
            engine.call_logged(Some(id), Some(&us), Some(true), &record, false);
            assert_eq!(shown(&engine), before, "{id}");
        }
    }

    #[tokio::test]
    async fn a_call_offered_here_is_theirs_whatever_the_history_says() {
        let (mut engine, _) = engine();
        engine.call_signal(&offer());
        let us: Jid = US.parse().unwrap();
        let mut record = record_with(&[CALLER]);
        record.group_jid = Some(GROUP.to_owned());
        engine.call_logged(Some("AB"), Some(&us), Some(true), &record, false);
        assert!(!engine.store.call("AB").unwrap().from_me);
        engine.call_logged(Some("CD"), Some(&us), Some(true), &record, false);
        assert!(engine.store.call("CD").unwrap().from_me);
        // Not said who started it: as it was known.
        engine.call_logged(Some("CD"), None, None, &record, false);
        assert!(engine.store.call("CD").unwrap().from_me);
    }

    #[tokio::test]
    async fn the_history_has_the_last_word_unless_we_talked_here() {
        use wa::call_log_record::CallResult;
        let (mut engine, _) = engine();
        let caller: Jid = CALLER.parse().unwrap();
        for (id, duration, kept) in [("AB", 0, "missed"), ("CD", 61, "answered")] {
            let call = Call {
                id: id.into(),
                peer: CALLER.into(),
                ts: 1_000,
                duration,
                result: "answered".into(),
                ..Call::default()
            };
            engine.store.add_call(&call).unwrap();
            let mut record = record_with(&[CALLER]);
            record.call_result = Some(CallResult::MISSED);
            engine.call_logged(Some(id), Some(&caller), Some(false), &record, true);
            assert_eq!(engine.store.call(id).unwrap().result, kept);
            // Saying nothing of it, it changes nothing.
            record.call_result = None;
            engine.call_logged(Some(id), Some(&caller), Some(false), &record, true);
            assert_eq!(engine.store.call(id).unwrap().result, kept);
        }
    }

    #[tokio::test]
    async fn the_history_replayed_corrects_without_bringing_lines_back() {
        let (mut engine, _) = engine();
        let caller: Jid = CALLER.parse().unwrap();
        let mut record = record_with(&[CALLER]);
        record.call_result = Some(wa::call_log_record::CallResult::MISSED);
        for id in ["kept", "deleted"] {
            record.start_time = record.start_time.map(|at| at + 1_000);
            engine.call_logged(Some(id), Some(&caller), Some(false), &record, false);
        }
        let gone = ["call-deleted".to_owned()];
        engine.store.remove_messages(CALLER, &gone).unwrap();
        record.call_result = Some(wa::call_log_record::CallResult::CONNECTED);
        record.duration = Some(65);
        for id in ["kept", "deleted", "new"] {
            engine.call_logged(Some(id), Some(&caller), Some(false), &record, true);
            assert_eq!(engine.store.call(id).unwrap().result, "answered");
        }
        let lines: Vec<_> = engine
            .store
            .messages(CALLER, 10)
            .unwrap()
            .into_iter()
            .map(|message| (message.id, message.text))
            .collect();
        assert_eq!(lines.len(), 2, "{lines:?}");
        for id in ["call-kept", "call-new"] {
            assert!(lines.contains(&(id.to_owned(), "📞 Voice call (1:05)".to_owned())));
        }
    }

    #[tokio::test]
    async fn a_voice_chat_going_on_without_us_is_not_in_calls() {
        use wa::call_log_record::{CallResult, CallType};
        let (mut engine, _) = engine();
        let caller: Jid = CALLER.parse().unwrap();
        let mut record = record_with(&[CALLER, "3@lid"]);
        record.group_jid = Some(GROUP.to_owned());
        record.call_type = Some(CallType::VOICE_CHAT);
        for (result, listed) in [
            (CallResult::ONGOING, 0),
            (CallResult::MISSED, 0),
            (CallResult::CONNECTED, 1),
        ] {
            record.call_result = Some(result);
            engine.call_logged(Some("AB"), Some(&caller), Some(false), &record, false);
            assert_eq!(engine.store.calls(10).unwrap().len(), listed);
        }
    }

    /// The library's word of an offer that was over when it got here.
    fn missed_while_away(engine: &mut Engine) {
        use whatsapp_rust::types::call::{MissedCall, MissedReason};
        engine.call_missed(&MissedCall::new(
            CALLER.parse().unwrap(),
            "AB".into(),
            at(1_000),
            MissedReason::Ended,
        ));
    }

    /// Where the only call is, and whether with video.
    fn listed(engine: &Engine) -> (String, bool, String) {
        let calls = engine.store.calls(10).unwrap();
        assert_eq!(calls.len(), 1);
        let call = calls[0].clone();
        (call.peer, call.video, call.result)
    }

    /// The group's call again, offered at `ts` with who is in it, as it is to
    /// a device that can answer.
    fn offer_at(ts: i64) -> IncomingCall {
        use whatsapp_rust::types::group_call::GroupCallUpdate;
        let mut call = offer();
        call.timestamp = Some(at(ts));
        call.group = Some(Box::new(
            GroupCallUpdate::builder()
                .call_id("AB".to_owned())
                .call_creator(CALLER.parse().unwrap())
                .transaction_id(1)
                .media("video".to_owned())
                .connected_limit(32)
                .joinable(true)
                .av_upgradable(true)
                .rekey_requested(false)
                .participants(Vec::new())
                .build(),
        ));
        call
    }

    #[tokio::test]
    async fn a_groups_call_declined_rings_again_when_its_people_ring_again() {
        let (mut engine, told) = engine();
        let rang = || {
            let told = told.lock().unwrap();
            told.iter()
                .filter(|event| event["type"] == "call_incoming")
                .count()
        };
        let times_out = |engine: &mut Engine, ts: i64| {
            engine.call_input(CallInput::IncomingTimedOut {
                call_id: "AB".into(),
                ts,
            });
        };
        engine.call_signal(&offer_at(1_000));
        engine.decline_call("AB");
        assert_eq!(rang(), 1);
        // The same offer, late.
        engine.call_signal(&offer_at(1_000));
        assert!(engine.calls.ringing.is_empty());
        // Another, half a minute on.
        engine.call_signal(&offer_at(1_030));
        assert_eq!(rang(), 2);
        // What is still to come of the first time doesn't end it: that it
        // rang long enough, and the phone's word that it was declined.
        times_out(&mut engine, 1_000);
        engine.resolve_ringing_from_log("AB", "rejected");
        assert!(engine.calls.ringing.contains_key("AB"));
        times_out(&mut engine, 1_030);
        assert!(engine.calls.ringing.is_empty());

        // Declined on the phone it is the same, and by what was offered
        // before that as well.
        engine.call_signal(&offer_at(1_060));
        assert_eq!(rang(), 3);
        engine.finish_ringing_elsewhere("AB", false);
        engine.call_signal(&offer_at(1_030));
        engine.call_signal(&offer_at(1_060));
        assert_eq!(rang(), 3);
        engine.call_signal(&offer_at(1_090));
        assert_eq!(rang(), 4);
    }

    #[test]
    fn a_groups_call_is_declined_where_it_is_answered() {
        let mut call = offer_at(1_000);
        assert_eq!(declined_to(&call).to_string(), "AB@call");
        // Whoever it was offered by.
        call.from = CALLER.parse().unwrap();
        assert_eq!(declined_to(&call).to_string(), "AB@call");
        // A person's goes to who calls, whose phone tells our others.
        call.group = None;
        assert_eq!(declined_to(&call).to_string(), CALLER);
    }

    #[tokio::test]
    async fn a_persons_call_that_is_over_never_rings_again() {
        let (mut engine, _) = engine();
        let offer_at = |ts: i64| {
            let mut call = offer();
            call.timestamp = Some(at(ts));
            if let CallAction::Offer { group_jid, .. } = &mut call.action {
                *group_jid = None;
            }
            call
        };
        engine.call_signal(&offer_at(1_000));
        assert!(engine.calls.ringing.contains_key("AB"));
        engine.decline_call("AB");
        engine.call_signal(&offer_at(1_030));
        assert!(engine.calls.ringing.is_empty());
    }

    #[tokio::test]
    async fn a_groups_call_missed_while_away_is_the_groups() {
        let (mut engine, _) = engine();
        engine.call_input(CallInput::Offer(Box::new(offer())));
        missed_while_away(&mut engine);
        let missed = (GROUP.to_owned(), true, "missed".to_owned());
        assert_eq!(listed(&engine), missed);
        let card = is("call-AB", "missed", "📹 Missed video call", 0, 0);
        assert_eq!(bubble(&engine), card);
        assert!(engine.store.messages(CALLER, 10).unwrap().is_empty());
        // The phone's history doesn't name the group, nor say it had video.
        let caller: Jid = CALLER.parse().unwrap();
        let mut record = record_with(&[CALLER, "3@lid"]);
        record.call_result = Some(wa::call_log_record::CallResult::MISSED);
        engine.call_logged(Some("AB"), Some(&caller), Some(false), &record, false);
        assert_eq!(listed(&engine), missed);
        assert!(engine.store.messages(CALLER, 10).unwrap().is_empty());
    }

    #[tokio::test]
    async fn a_call_filed_under_its_caller_moves_to_its_group() {
        let caller: Jid = CALLER.parse().unwrap();
        // Told of again with its group, or by the phone's history, even the
        // whole of it replayed.
        for replayed in [None, Some(false), Some(true)] {
            let (mut engine, told) = engine();
            missed_while_away(&mut engine);
            assert_eq!(listed(&engine).0, CALLER);
            assert_eq!(engine.store.messages(CALLER, 10).unwrap().len(), 1);
            if let Some(replayed) = replayed {
                let mut record = record_with(&[CALLER, "3@lid"]);
                record.call_result = Some(wa::call_log_record::CallResult::MISSED);
                record.group_jid = Some(GROUP.to_owned());
                record.is_video = Some(true);
                engine.call_logged(Some("AB"), Some(&caller), Some(false), &record, replayed);
            } else {
                engine.call_input(CallInput::Offer(Box::new(offer())));
                missed_while_away(&mut engine);
            }
            assert_eq!(listed(&engine), (GROUP.into(), true, "missed".into()));
            let (id, missed, text, ..) = bubble(&engine);
            assert_eq!(
                (id.as_str(), missed.as_str(), text.as_str()),
                ("call-AB", "missed", "📹 Missed video call")
            );
            assert!(engine.store.messages(CALLER, 10).unwrap().is_empty());
            let gone = told.lock().unwrap().iter().any(|event| {
                event["type"] == "expired"
                    && event["chat"] == CALLER
                    && event["ids"][0] == "call-AB"
            });
            assert!(gone, "the line goes from the window too");
        }
    }

    #[tokio::test]
    async fn whoever_leaves_a_groups_call_is_out_of_it_till_rung_again() {
        let (mut engine, _) = engine();
        engine.calls.current = Some(Current {
            state: "active",
            answered: Some(now()),
            group: true,
            ..Current::new(1, GROUP, Sights::default())
        });
        let is = |engine: &Engine| engine.calls.current.as_ref().unwrap().people[0].1;
        let said = |engine: &mut Engine, state: &str| {
            engine.call_input(CallInput::Roster {
                generation: 1,
                people: vec![(CALLER.parse().unwrap(), state.to_owned())],
            });
            is(engine)
        };
        for (state, expected) in [
            ("invited", "ringing"),
            ("receipt", "ringing"),
            ("rejected", "declined"),
            ("connected", "connected"),
            // Whatever the server calls it.
            ("something", "left"),
            ("something", "left"),
            ("receipt", "ringing"),
            ("connected", "connected"),
            ("disconnected", "left"),
            // As it really goes: rung, they say no; rung again, they come,
            // and leave.
            ("receipt", "ringing"),
            ("invited", "declined"),
            ("receipt", "ringing"),
            ("connected", "connected"),
            ("invited", "left"),
            ("disconnected", "left"),
        ] {
            assert_eq!(said(&mut engine, state), expected, "{state}");
        }

        let rung = |engine: &mut Engine, rings| {
            engine.call_input(CallInput::Rung {
                generation: 1,
                person: CALLER.into(),
                rings,
            });
            is(engine)
        };
        assert_eq!(rung(&mut engine, true), "ringing");
        // An older ringing's end doesn't cut this one short.
        assert_eq!(rung(&mut engine, false), "ringing");
        let current = engine.calls.current.as_mut().unwrap();
        current.seats.get_mut(CALLER).unwrap().rings_till = Some(Instant::now());
        assert_eq!(rung(&mut engine, false), "left");

        // Rung again, they say no: at once, not when it has rung out.
        assert_eq!(rung(&mut engine, true), "ringing");
        engine.calls.current.as_mut().unwrap().id = "AB".into();
        let mut no = offer();
        no.participant = Some(CALLER.parse().unwrap());
        no.action = CallAction::Reject {
            call_id: "AB".into(),
            call_creator: CALLER.parse().unwrap(),
            reason: None,
        };
        engine.call_signal(&no);
        assert_eq!(is(&engine), "declined");
        assert_eq!(rung(&mut engine, true), "ringing");
    }

    #[tokio::test]
    async fn a_call_that_failed_here_and_was_taken_on_the_phone_is_not_missed() {
        let taken_on_the_phone = || {
            let mut call = offer();
            call.action = CallAction::Terminate {
                call_id: "AB".into(),
                call_creator: CALLER.parse().unwrap(),
                reason: Some("accepted_elsewhere".into()),
                duration: None,
                audio_duration: None,
            };
            call
        };
        // The phone takes it once it failed here, or while it still connects.
        for failed_first in [true, false] {
            let (mut engine, _) = engine();
            engine.call_signal(&offer_at(1_000));
            engine.calls.ringing.remove("AB");
            engine.calls.current = Some(Current {
                id: "AB".into(),
                state: "connecting",
                group: true,
                video: true,
                caller: CALLER.into(),
                ts: 1_000,
                ..Current::new(1, GROUP, Sights::default())
            });
            if failed_first {
                engine.finish_call("failed", "");
                assert_eq!(listed(&engine).2, "missed");
                engine.call_signal(&taken_on_the_phone());
            } else {
                engine.call_signal(&taken_on_the_phone());
                engine.finish_call("failed", "");
            }
            assert_eq!(listed(&engine), (GROUP.into(), true, "answered".into()));
            assert_eq!(bubble(&engine).1, "", "nor in the group");
        }
        // Nor does its offer ring, when it comes only after that.
        let (mut engine, _) = engine();
        engine.call_signal(&taken_on_the_phone());
        engine.call_signal(&offer_at(1_000));
        assert!(engine.calls.ringing.is_empty());
    }

    #[tokio::test]
    async fn a_groups_call_nobody_here_was_told_of_is_left_to_the_phone() {
        let (mut engine, _) = engine();
        answered_on_the_phone(&mut engine);
        assert!(engine.store.calls(10).unwrap().is_empty());
        assert!(engine.store.messages("AB@call", 10).unwrap().is_empty());
    }

    #[test]
    fn the_latest_offers_are_remembered_as_first_told() {
        let mut calls = Calls::default();
        let offer = |ts: i64| Offered {
            peer: "1@g.us".into(),
            caller: "2@s.whatsapp.net".into(),
            from_me: false,
            video: false,
            ts,
        };
        calls.remember_offered("A", offer(1));
        calls.remember_offered("A", offer(2));
        assert_eq!(calls.offered("A"), Some(&offer(1)));
        // First only who called, then whose it is.
        let named = offer(5);
        calls.remember_offered(
            "C",
            Offered {
                peer: named.caller.clone(),
                ts: 4,
                ..named.clone()
            },
        );
        calls.remember_offered("C", named.clone());
        assert_eq!(calls.offered("C"), Some(&Offered { ts: 4, ..named }));
        for n in 0..64 {
            calls.remember_offered(&format!("B{n}"), offer(3));
        }
        assert_eq!(calls.offered("A"), None);
        assert!(calls.offered("B0").is_some() && calls.offered.len() == 64);
    }

    #[test]
    fn one_who_loses_ours_doesnt_make_it_worse_for_all() {
        let start = Instant::now();
        let at = |seconds| start + Duration::from_secs(seconds);
        let mut reports = Reports::default();
        // Alone, it is as they say.
        assert_eq!(reports.lowest(1, 60, at(0)), 60);
        assert_eq!(reports.lowest(2, 0, at(1)), 0);
        assert_eq!(reports.lowest(1, 80, at(2)), 0);
        // Everyone loses it: it is our way that is bad.
        assert_eq!(reports.lowest(2, 40, at(3)), 40);
        // Whoever says nothing for long doesn't count.
        reports.lowest(2, 0, at(4));
        assert_eq!(reports.lowest(1, 80, at(9)), 80);
    }

    #[tokio::test]
    async fn a_groups_people_show_while_their_cameras_are_on() {
        let (mut engine, told) = engine();
        let (one, other) = ("2@s.whatsapp.net", "3@s.whatsapp.net");
        engine.calls.current = Some(Current {
            state: "active",
            answered: Some(1),
            group: true,
            ..Current::new(1, GROUP, Sights::default())
        });
        let people = |states: [&str; 2]| CallInput::Roster {
            generation: 1,
            people: [one, other]
                .iter()
                .zip(states)
                .map(|(id, state)| (id.parse().unwrap(), state.to_owned()))
                .collect(),
        };
        let picture = |of: &str, number| CallInput::Picture {
            generation: 1,
            of: Some(of.parse().unwrap()),
            number,
        };
        let camera = |state| CallInput::TheirVideo {
            generation: 1,
            from: "2:7@s.whatsapp.net".parse().unwrap(),
            state,
            token: None,
        };
        let shown = || -> Vec<u64> {
            let told = told.lock().unwrap();
            told.last().unwrap()["participants"]
                .as_array()
                .unwrap()
                .iter()
                .map(|person| person["picture"].as_u64().unwrap())
                .collect()
        };
        engine.call_input(people(["connected", "ringing"]));
        assert_eq!(shown(), [0, 0]);
        engine.call_input(picture(one, 4));
        assert_eq!(shown(), [4, 0]);
        // Its picture is there a moment before they are in the call.
        engine.call_input(picture(other, 5));
        assert_eq!(shown(), [4, 0]);
        engine.call_input(people(["connected", "connected"]));
        assert_eq!(shown(), [4, 5]);
        // Off: the last pieces aren't shown. On again: the same picture, or
        // the one that begins, though nobody said so.
        engine.call_input(camera(VideoState::Stopped));
        assert_eq!(shown(), [0, 5]);
        engine.call_input(camera(VideoState::Enabled));
        assert_eq!(shown(), [4, 5]);
        engine.call_input(camera(VideoState::Paused));
        engine.call_input(picture(one, 0));
        engine.call_input(picture(one, 6));
        assert_eq!(shown(), [6, 5]);
        // One who left and is back shows once there is something new of them.
        engine.call_input(people(["connected", "disconnected"]));
        assert_eq!(shown(), [6, 0]);
        engine.call_input(people(["connected", "connected"]));
        assert_eq!(shown(), [6, 0]);
        engine.call_input(picture(other, 7));
        assert_eq!(shown(), [6, 7]);
        // It is a voice call from now on: nothing of anyone is left.
        engine.call_input(CallInput::TheirScreen {
            generation: 1,
            participant: other.parse().unwrap(),
            shares: true,
        });
        engine.calls.current.as_mut().unwrap().upgrade = Upgrade::from_the_start(true);
        engine.call_input(CallInput::WithVideo {
            generation: 1,
            video: false,
        });
        assert_eq!(shown(), [0, 0]);
        assert!(engine.calls.current.unwrap().sharing.is_empty());
    }

    #[test]
    fn whose_picture_is_a_screen_is_told() {
        let (mut engine, told) = engine();
        let (give, mut inputs) = mpsc::unbounded_channel();
        engine.inputs = give;
        let other = "2@s.whatsapp.net";
        let screen = |of: &str, shares| CallInput::TheirScreen {
            generation: 1,
            participant: of.parse().unwrap(),
            shares,
        };
        let last = || told.lock().unwrap().last().unwrap().clone();
        for group in [true, false] {
            engine.calls.current = Some(Current {
                state: "active",
                answered: Some(1),
                group,
                ..Current::new(1, if group { GROUP } else { other }, Sights::default())
            });
            if group {
                engine.call_input(CallInput::Roster {
                    generation: 1,
                    people: vec![(other.parse().unwrap(), "connected".to_owned())],
                });
            }
            let shares = || {
                let last = last();
                (
                    last["they_share"].as_bool().unwrap(),
                    group && last["participants"][0]["shares"].as_bool().unwrap(),
                )
            };
            let begun = if group { (false, true) } else { (true, false) };
            engine.call_input(screen("2:7@s.whatsapp.net", true));
            assert_eq!(shares(), begun);
            // Ours, of which the others are told: no news of theirs.
            let before = told.lock().unwrap().len();
            engine.call_input(screen("9:2@s.whatsapp.net", true));
            assert_eq!(told.lock().unwrap().len(), before);
            engine.call_input(screen(other, false));
            assert_eq!(shares(), (false, false));
            // It goes with their picture, at once: not after one shared next.
            engine.call_input(screen(other, true));
            engine.call_input(CallInput::TheirVideo {
                generation: 1,
                from: other.parse().unwrap(),
                state: VideoState::Stopped,
                token: None,
            });
            engine.call_input(screen(other, true));
            while let Ok(Input::Call(waiting)) = inputs.try_recv() {
                engine.call_input(waiting);
            }
            assert_eq!(shares(), begun);
            engine.call_input(screen(other, false));
            // One who leaves shares nothing any more, back again neither.
            if group {
                engine.call_input(screen(other, true));
                for state in ["disconnected", "connected"] {
                    engine.call_input(CallInput::Roster {
                        generation: 1,
                        people: vec![(other.parse().unwrap(), state.to_owned())],
                    });
                    assert_eq!(shares(), (false, false), "{state}");
                }
            }
        }
    }

    #[test]
    fn a_microphone_nobody_could_be_told_of_shows_as_it_is() {
        let (mut engine, told) = engine();
        engine.calls.current = Some(Current::new(1, GROUP, Sights::default()));
        engine.mute_call(true);
        engine.mute_call(false);
        engine.call_input(CallInput::MuteStays {
            generation: 1,
            muted: true,
        });
        assert_eq!(told.lock().unwrap().last().unwrap()["muted"], true);
        assert!(engine.calls.current.unwrap().muted);
    }

    #[tokio::test]
    async fn a_call_answered_in_its_last_moment_is_let_connect() {
        for (state, group, goes_on) in [
            ("connecting", false, true),
            ("connecting", true, false),
            ("ringing", false, false),
        ] {
            let (mut engine, told) = engine();
            engine.calls.current = Some(Current {
                state,
                group,
                from_me: true,
                ..Current::new(1, CALLER, Sights::default())
            });
            let rang = |late| CallInput::RangOut {
                generation: 1,
                late,
            };
            engine.call_input(rang(false));
            assert_eq!(engine.calls.current.is_some(), goes_on, "{state} {group}");
            engine.call_input(rang(true));
            assert!(engine.calls.current.is_none());
            let told = told.lock().unwrap();
            let last = told
                .iter()
                .rfind(|event| event["type"] == "call_state")
                .unwrap();
            assert_eq!(last["reason"], "unanswered");
        }
    }

    #[tokio::test]
    async fn a_persons_call_somebody_is_added_to_goes_on_as_a_groups() {
        const THIRD: &str = "3@s.whatsapp.net";
        let (mut engine, told) = engine();
        engine.calls.current = Some(Current {
            id: "AB".into(),
            state: "active",
            answered: Some(now() - 60),
            from_me: true,
            picture: 7,
            ..Current::new(1, CALLER, Sights::default())
        });
        let roster = |added: &str| CallInput::Roster {
            generation: 1,
            people: [(US, "connected"), (CALLER, "connected"), (THIRD, added)]
                .map(|(who, state)| (who.parse().unwrap(), state.to_owned()))
                .into(),
        };
        // Nothing was said of anybody: it is a person's.
        engine.call_input(CallInput::Roster {
            generation: 1,
            people: Vec::new(),
        });
        assert!(!engine.calls.current.as_ref().unwrap().group);

        engine.call_input(roster("invited"));
        // Its last word comes after: nobody's picture is the call's own now.
        engine.call_input(CallInput::Picture {
            generation: 1,
            of: None,
            number: 7,
        });
        let last = told.lock().unwrap().last().unwrap().clone();
        assert_eq!(
            (&last["type"], &last["id"]),
            (&"call_state".into(), &"AB".into())
        );
        assert_eq!(last["group"], true);
        assert_eq!(last["state"], "active");
        assert_eq!(last["picture"], 0);
        let states: Vec<_> = last["participants"]
            .as_array()
            .unwrap()
            .iter()
            .map(|one| (one["id"].clone(), one["state"].clone()))
            .collect();
        assert_eq!(
            states,
            [
                (CALLER.into(), "connected".into()),
                (THIRD.into(), "ringing".into())
            ]
        );

        // The list of calls has it once, with both, under who was called.
        engine.call_input(roster("connected"));
        engine.end_call();
        let calls = engine.store.calls(10).unwrap();
        assert_eq!(calls.len(), 1);
        assert_eq!(
            (calls[0].peer.as_str(), calls[0].result.as_str()),
            (CALLER, "answered")
        );
        let with: Vec<_> = calls[0].people.iter().map(|one| one.id.as_str()).collect();
        assert_eq!(with, [CALLER, THIRD]);
    }

    #[test]
    fn who_speaks_is_told_of_a_groups_call_only() {
        let (mut engine, told) = engine();
        for group in [true, false] {
            engine.calls.current = Some(Current {
                state: "active",
                group,
                ..Current::new(1, GROUP, Sights::default())
            });
            engine.call_input(CallInput::Speaking {
                generation: 1,
                who: Speaking {
                    us: true,
                    people: vec!["2@s.whatsapp.net".parse().unwrap()],
                },
            });
            let told = std::mem::take(&mut *told.lock().unwrap());
            let said: Vec<_> = told
                .iter()
                .filter(|event| event["type"] == "call_speaking")
                .map(|event| (event["us"].clone(), event["people"].clone()))
                .collect();
            let expected = (true.into(), serde_json::json!(["2@s.whatsapp.net"]));
            assert_eq!(said, if group { vec![expected] } else { vec![] });
        }
    }

    #[test]
    fn mending_the_picture_is_not_sound_that_failed() {
        use MediaSilenceReason::{CodecRejectingFrames, UnexpectedPayloadType};
        assert!(!silence_tells(UnexpectedPayloadType, true));
        assert!(silence_tells(UnexpectedPayloadType, false));
        assert!(silence_tells(CodecRejectingFrames, true));
    }

    #[test]
    fn phases_read_as_the_window_shows_them() {
        assert_eq!(phase_name(None), "calling");
        assert_eq!(phase_name(Some(CallPhase::Calling)), "calling");
        assert_eq!(phase_name(Some(CallPhase::Ringing)), "ringing");
        assert_eq!(phase_name(Some(CallPhase::Connecting)), "connecting");
        assert_eq!(phase_name(Some(CallPhase::Active)), "active");
        assert_eq!(phase_name(Some(CallPhase::Ended)), "ended");
        // A group's is on with somebody in it besides us.
        let roster = |states: [&str; 2]| -> Vec<(Jid, String)> {
            let who = [US, CALLER].map(|id| id.parse().unwrap());
            who.into_iter().zip(states.map(str::to_owned)).collect()
        };
        let both = roster(["connected"; 2]);
        for (phase, roster, is) in [
            (CallPhase::Connecting, &both, "active"),
            (CallPhase::Connecting, &Vec::new(), "connecting"),
            (
                CallPhase::Connecting,
                &roster(["connected", "invited"]),
                "connecting",
            ),
            (CallPhase::Calling, &both, "calling"),
            (CallPhase::Ended, &both, "ended"),
        ] {
            assert_eq!(phase_with(Some(phase), roster), is);
        }
    }
}
