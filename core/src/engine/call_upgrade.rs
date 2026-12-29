//! A voice call with a person becoming a video call, as WhatsApp's: one side
//! asks, by turning its camera on, and the other says yes or no. Their phone
//! asks for five seconds and gives up by itself; ours is asked again a few
//! times, as nobody finds the button that fast. Once it is a video call each
//! camera comes and goes without asking (see [`super::call_camera`]).

use std::time::{Duration, Instant};

use whatsapp_rust::types::call::VideoState;
use whatsapp_rust::voip::{CallHandle, VIDEO_UPGRADE_TIMEOUT, VideoUpgradeToken};
use whatsapp_rust::{CallError, Jid};

use super::call_video::Sight;
use super::calling::CallInput;
use super::{Engine, Event, Input};
use crate::h264;

/// How many times we ask, one after the other...
const ASKS: u32 = 4;
/// ...so long after the last: before the library takes it back.
const ASK_AGAIN: Duration = Duration::from_secs(4);
/// How often the answer is looked for.
const LOOK: Duration = Duration::from_millis(100);

/// Between voice and video.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
enum Stage {
    #[default]
    Voice,
    /// We asked, and they haven't answered yet.
    Asking,
    /// They asked, and are being told yes.
    TakingUp,
    Video,
}

/// How a call stands between voice and video.
#[derive(Debug, Default)]
pub(super) struct Upgrade {
    stage: Stage,
    /// They ask, with this.
    asked: Option<VideoUpgradeToken>,
    /// They were told no, or rather nothing: it isn't shown any more. There
    /// is no word for no; their phone gives up in a moment.
    put_off: bool,
}

/// What to do about what they said.
#[derive(Debug, PartialEq, Eq)]
enum Do {
    Nothing,
    /// The window is told how it stands now.
    Show,
    /// They no longer ask.
    Withdrawn,
    /// Their camera again, in a call that has video: no question to anyone.
    TakeUp(VideoUpgradeToken),
    /// It is a voice call again.
    Over,
}

/// How our asking, or taking up theirs, went.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) enum Answer {
    Yes,
    No,
    /// They didn't say.
    Nothing,
    /// Our camera was turned off before they did.
    TakenBack,
    /// They had given up by then.
    TooLate,
    Failed,
    /// So is the call.
    Over,
}

impl Upgrade {
    /// For a call made, or answered, with video.
    pub fn from_the_start(video: bool) -> Self {
        Self {
            stage: if video { Stage::Video } else { Stage::Voice },
            ..Self::default()
        }
    }

    /// The call is a group's from now on: nobody asks for video in one, and
    /// what they asked for before is no longer answered.
    pub fn of_group(&mut self) {
        self.asked = None;
        self.put_off = false;
    }

    /// Cameras come and go without asking.
    pub fn is_video(&self) -> bool {
        self.stage == Stage::Video
    }

    /// Who asks, as the window knows it.
    pub fn asks(&self) -> &'static str {
        match self.stage {
            Stage::Asking => "ours",
            Stage::Voice if self.asked.is_some() && !self.put_off => "theirs",
            _ => "",
        }
    }

    /// The other side's word on its camera.
    fn heard(&mut self, state: VideoState, token: Option<VideoUpgradeToken>) -> Do {
        if state.is_upgrade_request() {
            return match (self.stage, token) {
                (Stage::Video, Some(token)) => Do::TakeUp(token),
                (Stage::Voice, Some(token)) => {
                    // The same one again (they ask more than once, too)
                    // doesn't come back when it was put off.
                    if self.asked != Some(token) {
                        self.asked = Some(token);
                        self.put_off = false;
                    }
                    Do::Show
                }
                // Both asked at once, which is a yes: the library says it.
                _ => Do::Nothing,
            };
        }
        let shown = self.asks() == "theirs";
        self.asked = None;
        match state {
            VideoState::Disabled
            | VideoState::UpgradeCancel
            | VideoState::UpgradeCancelByTimeout
            | VideoState::Error => {
                if self.stage == Stage::Video {
                    self.stage = Stage::Voice;
                    Do::Over
                } else if shown {
                    Do::Withdrawn
                } else {
                    Do::Nothing
                }
            }
            _ if shown => Do::Withdrawn,
            _ => Do::Nothing,
        }
    }
}

/// What the library's view of both sides (ours, theirs) says of our asking;
/// None while they haven't answered.
fn answer(states: Option<(VideoState, VideoState)>) -> Option<Answer> {
    let Some((ours, theirs)) = states else {
        return Some(Answer::Over);
    };
    if ours.is_upgrade_request() {
        None
    } else if !ours.is_inactive_for_call_mode() {
        Some(Answer::Yes)
    } else if theirs == VideoState::UpgradeReject {
        Some(Answer::No)
    } else {
        Some(Answer::Nothing)
    }
}

/// Asks the other side for video, till they answer, or long enough.
async fn ask(call: &CallHandle, sight: &Sight) -> Answer {
    for time in 1..=ASKS {
        if time == 1 {
            let asked = call.start_video(sight.camera.clone(), sight.screen.clone());
            if let Err(error) = asked.await {
                log::warn!("call: not asked for video: {error}");
                return Answer::Failed;
            }
        } else if let Err(error) = call.re_request_video_upgrade().await {
            // Answered just now, or not sent: what follows tells.
            log::debug!("call: not asked for video again: {error}");
        }
        let long = if time < ASKS {
            ASK_AGAIN
        } else {
            // Till the library has taken it back.
            VIDEO_UPGRADE_TIMEOUT + Duration::from_secs(1)
        };
        let began = Instant::now();
        while began.elapsed() < long {
            if let Some(answer) = answer(call.video_states()) {
                return answer;
            }
            if !sight.camera.is_on() {
                let _ = call.stop_video().await;
                return Answer::TakenBack;
            }
            tokio::time::sleep(LOOK).await;
        }
    }
    let _ = call.stop_video().await;
    Answer::Nothing
}

/// Says yes to theirs.
async fn take_up(call: &CallHandle, sight: &Sight, token: VideoUpgradeToken) -> Answer {
    let (camera, screen) = (sight.camera.clone(), sight.screen.clone());
    match call.accept_video(token, camera, screen).await {
        Ok(()) => Answer::Yes,
        Err(CallError::VideoUpgradeExpired) => Answer::TooLate,
        Err(error) => {
            log::warn!("call: their video not taken up: {error}");
            Answer::Failed
        }
    }
}

impl Engine {
    /// Our camera on or off in the call under way. In a voice call, on asks
    /// for video (or takes it up, should they be asking); a group's can't be
    /// asked.
    pub(super) fn call_camera(&mut self, on: bool) {
        let Some(current) = &mut self.calls.current else {
            return;
        };
        if (current.group || current.link) && !current.upgrade.is_video() {
            return;
        }
        if on && current.upgrade.stage == Stage::Voice {
            match current.upgrade.asked.take() {
                Some(token) => self.take_up_video(token, true),
                None => self.ask_for_video(),
            }
        } else if let Some(sight) = current.sight.get() {
            // While they are asked, that is seen by who asks.
            sight.camera.turn(on);
            self.settle_camera();
        }
    }

    /// Our screen shared in the video call under way, in place of our camera;
    /// or nothing of us any more.
    pub(super) fn call_screen(&mut self, on: bool) {
        let Some(current) = &self.calls.current else {
            return;
        };
        if let Some(sight) = current.sight.get()
            && current.upgrade.is_video()
            && sight.camera.shares() != on
        {
            sight.camera.share(on);
            self.settle_camera();
        }
    }

    /// They ask for video: yes, with our camera on or off, or not now.
    pub(super) fn answer_video(&mut self, accept: bool, camera: bool) {
        let Some(current) = &mut self.calls.current else {
            return;
        };
        if !accept {
            current.upgrade.put_off = true;
            self.emit_call("", "");
        } else if let Some(token) = current.upgrade.asked.take() {
            self.take_up_video(token, camera);
        } else if current.upgrade.stage == Stage::Voice {
            self.video_answered(Answer::TooLate);
        }
    }

    fn ask_for_video(&mut self) {
        let Some((sight, call, generation)) = self.pictures(true, Stage::Asking) else {
            self.video_answered(Answer::Failed);
            return;
        };
        log::info!("call: we ask for video");
        self.emit_call("", "");
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let answer = ask(&call, &sight).await;
            let _ = inputs.send(Input::Call(CallInput::VideoAnswered { generation, answer }));
        });
    }

    fn take_up_video(&mut self, token: VideoUpgradeToken, camera: bool) {
        let Some((sight, call, generation)) = self.pictures(camera, Stage::TakingUp) else {
            self.video_answered(Answer::Failed);
            return;
        };
        self.emit_call("", "");
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let answer = take_up(&call, &sight, token).await;
            let _ = inputs.send(Input::Call(CallInput::VideoAnswered { generation, answer }));
        });
    }

    /// The call's pictures, made now if it had none, for a change to `stage`;
    /// None while it isn't answered, or when there can't be any.
    fn pictures(&mut self, camera: bool, stage: Stage) -> Option<(Sight, CallHandle, u64)> {
        let current = self.calls.current.as_mut()?;
        if current.state != "active" {
            return None;
        }
        let call = current.handle.clone()?;
        let sight = match current.sight.get() {
            Some(sight) => sight,
            None => {
                let group = current.group || current.link;
                let sight = Sight::open(current.generation, &self.inputs, camera, group)?;
                sight.screen.of(&call);
                current.sight.get_or_init(|| sight)
            }
        }
        .clone();
        if current.group || current.link {
            sight.camera.among(current.connected());
        }
        // Our screen stays, where that is what they see of us.
        if !(camera && sight.camera.shares()) {
            sight.camera.turn(camera);
        }
        sight.camera.waits();
        current.upgrade.stage = stage;
        Some((sight, call, current.generation))
    }

    /// A group's call goes from voice to video, or back, by its people's doing:
    /// so does ours, with our camera off till it is turned on.
    pub(super) fn follow_group_video(&mut self) {
        let Some(current) = &mut self.calls.current else {
            return;
        };
        match (current.with_video, current.upgrade.stage) {
            (Some(true), Stage::Voice) => {}
            (Some(false), Stage::Video) => {
                log::info!("call: the group's is a voice call now");
                current.upgrade.stage = Stage::Voice;
                current.all_unseen();
                if let Some(sight) = current.sight.get() {
                    sight.camera.ends();
                }
                self.video_notice("video_over");
                self.emit_call("", "");
                return;
            }
            _ => return,
        }
        // Not answered yet: it is taken up once it is.
        let Some((sight, call, generation)) = self.pictures(false, Stage::TakingUp) else {
            return;
        };
        log::info!("call: the group's is a video call now");
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let resumed = call.resume_video(sight.camera.clone(), sight.screen.clone());
            let answer = match resumed.await {
                Ok(()) => Answer::Yes,
                Err(error) => {
                    log::warn!("call: the group's video not taken up: {error}");
                    Answer::Failed
                }
            };
            let _ = inputs.send(Input::Call(CallInput::VideoAnswered { generation, answer }));
        });
    }

    /// What came of asking them, or of taking up theirs.
    pub(super) fn video_answered(&mut self, answer: Answer) {
        let Some(current) = &mut self.calls.current else {
            return;
        };
        log::info!("call: video, asked for: {answer:?}");
        // Taken back by them the moment it was agreed on.
        let gone = answer == Answer::Yes
            && current
                .handle
                .as_ref()
                .and_then(CallHandle::video_states)
                .is_none_or(|(ours, _)| ours.is_inactive_for_call_mode());
        if answer == Answer::Yes && !gone {
            current.upgrade.stage = Stage::Video;
            current.video = true;
            if let Some(sight) = current.sight.get() {
                sight.camera.begins();
                sight.screen.begins();
            }
            // Turned off meanwhile, or taken up without it: they are told.
            self.settle_camera();
            self.emit_call("", "");
            return;
        }
        current.upgrade.stage = Stage::Voice;
        let sight = current.sight.get();
        if answer == Answer::TakenBack && sight.is_some_and(|sight| sight.camera.is_on()) {
            // And on again before that was through.
            self.ask_for_video();
            return;
        }
        if let Some(sight) = sight {
            sight.camera.ends();
        }
        self.video_notice(match answer {
            Answer::Yes => "video_over",
            Answer::No => "video_declined",
            Answer::Nothing => "video_unanswered",
            Answer::TooLate => "video_withdrawn",
            Answer::Failed if h264::is_off() => "video_off",
            Answer::Failed => "video_failed",
            Answer::TakenBack | Answer::Over => "",
        });
        self.emit_call("", "");
    }

    /// The other side's word on its camera, as the library passed it on.
    pub(super) fn their_video(
        &mut self,
        from: &Jid,
        state: VideoState,
        token: Option<VideoUpgradeToken>,
    ) {
        let Some(current) = &mut self.calls.current else {
            return;
        };
        if current.group || current.link {
            self.group_camera(from, state);
            return;
        }
        let next = current.upgrade.heard(state, token);
        log::info!(
            "call: their camera ({}): {state:?}; {next:?}",
            if from.device == 0 { "phone" } else { "linked" }
        );
        match next {
            Do::Nothing => {}
            Do::Show => self.emit_call("", ""),
            Do::Withdrawn => {
                self.video_notice("video_withdrawn");
                self.emit_call("", "");
            }
            Do::TakeUp(token) => {
                let camera = current
                    .sight
                    .get()
                    .is_some_and(|sight| sight.camera.is_on());
                self.take_up_video(token, camera);
            }
            Do::Over => {
                if let Some(sight) = current.sight.get() {
                    sight.camera.ends();
                }
                self.video_notice("video_over");
                self.emit_call("", "");
            }
        }
    }

    /// A video call without a picture, as the user turned OpenH264 off: that
    /// is why, and it goes on with voice.
    pub(super) fn tell_if_video_is_off(&self, video: bool) {
        if video && h264::is_off() {
            self.video_notice("video_off");
        }
    }

    fn video_notice(&self, notice: &str) {
        if let (Some(current), false) = (&self.calls.current, notice.is_empty()) {
            self.emit.emit(&Event::CallNotice {
                id: &current.id,
                notice,
            });
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn token(epoch: u64) -> VideoUpgradeToken {
        VideoUpgradeToken::builder()
            .generation(1)
            .epoch(epoch)
            .build()
    }

    #[test]
    fn they_ask_till_they_give_up() {
        let mut call = Upgrade::from_the_start(false);
        let asks = VideoState::UpgradeRequestV2;
        assert_eq!((call.asks(), call.is_video()), ("", false));
        assert_eq!(call.heard(asks, Some(token(1))), Do::Show);
        assert_eq!(call.asks(), "theirs");
        assert_eq!(
            call.heard(VideoState::UpgradeCancelByTimeout, None),
            Do::Withdrawn
        );
        assert_eq!(call.asks(), "");
        // Put off, it doesn't come back with the same one said again, nor is
        // its end told; another is another.
        call.heard(asks, Some(token(2)));
        call.put_off = true;
        assert_eq!(call.asks(), "");
        call.heard(asks, Some(token(2)));
        assert_eq!(call.asks(), "");
        assert_eq!(call.heard(VideoState::UpgradeCancel, None), Do::Nothing);
        call.heard(asks, Some(token(3)));
        assert_eq!(call.asks(), "theirs");
        // Both at once: the library made it a video call.
        call.stage = Stage::Asking;
        assert_eq!(call.heard(asks, None), Do::Nothing);
        assert_eq!(call.asks(), "ours");
    }

    #[test]
    fn in_a_video_call_nobody_is_asked() {
        let mut call = Upgrade::from_the_start(true);
        assert!(call.is_video());
        for state in [
            VideoState::Stopped,
            VideoState::Enabled,
            VideoState::Paused,
            VideoState::Enabled,
        ] {
            assert_eq!(call.heard(state, None), Do::Nothing);
        }
        let again = call.heard(VideoState::UpgradeRequestV2, Some(token(1)));
        assert_eq!(again, Do::TakeUp(token(1)));
        assert_eq!(call.asks(), "");
        // Back to voice: from then on it is asked again.
        assert_eq!(call.heard(VideoState::Disabled, None), Do::Over);
        assert!(!call.is_video());
        let asked = call.heard(VideoState::UpgradeRequest, Some(token(2)));
        assert_eq!((asked, call.asks()), (Do::Show, "theirs"));
    }

    #[test]
    fn their_answer_is_read_from_how_both_sides_stand() {
        use VideoState::*;
        for (ours, theirs, says) in [
            (UpgradeRequestV2, Disabled, None),
            (UpgradeRequestV2, UpgradeReject, None),
            (Enabled, Enabled, Some(Answer::Yes)),
            (Disabled, UpgradeReject, Some(Answer::No)),
            (Disabled, UpgradeRejectByTimeout, Some(Answer::Nothing)),
            (Disabled, Disabled, Some(Answer::Nothing)),
        ] {
            assert_eq!(answer(Some((ours, theirs))), says, "{ours:?} {theirs:?}");
        }
        assert_eq!(answer(None), Some(Answer::Over));
    }
}
