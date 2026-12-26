//! Security codes: the sixty digits that are the same on both sides of a chat
//! when nobody sits between them, and WhatsApp's notifications when a contact's
//! changes (they reinstalled WhatsApp or changed phones): a line in their chat
//! says so, if the setting is on.

use std::time::Duration;

use super::{Engine, Event, Message, now};
use whatsapp_rust::types::events::IdentityChange;
use whatsapp_rust::wacore::iq::abprops::{AbProp, web};
use whatsapp_rust::{Jid, SecurityCodeVersion, SignalError};

/// A second report of the same change (the server's and the one seen
/// while decrypting) within this many seconds adds nothing.
const SAME_CHANGE_SECONDS: i64 = 600;

/// The id our notice lines start with, so the app can open their dialog.
pub(super) const SECURITY_ID: &str = "security-";

/// Whether WhatsApp makes the code from people's own ids, as it does where
/// they can hide their number, and no longer from their numbers. The two are
/// different digits, so ours has to be the one their phone shows: WhatsApp's
/// server says which.
pub(super) const CODE_BY_ID: AbProp = web::USERNAME_SECURITY_CODE_GENERATION;

/// Asking for everybody's devices, and their keys, is given up after this.
const CODE_WITHIN: Duration = Duration::from_secs(25);

/// Which code a chat has. Somebody whose number we don't know has only the one
/// made from ids.
fn code_version(by_id: Option<bool>, peer: &Jid) -> SecurityCodeVersion {
    if peer.is_lid() || by_id.unwrap_or(false) {
        SecurityCodeVersion::V4
    } else {
        SecurityCodeVersion::V3
    }
}

/// Why there is no code, for the window: "business" for one that has Meta
/// answer for it, whose keys aren't its own.
fn why_no_code(error: &SignalError) -> &'static str {
    match error {
        SignalError::Unsupported(_) => "business",
        _ => "failed",
    }
}

/// The same for the log, without anybody's id in it.
fn code_error(error: &SignalError) -> &str {
    match error {
        SignalError::Unsupported(why) | SignalError::InvalidInput(why) => why,
        SignalError::SessionSetup(_) => "no session with one of the devices",
        SignalError::Store(_) | SignalError::SessionCheck(_) => "the session's store",
        SignalError::Internal(_) => "the devices weren't told",
        _ => "a key",
    }
}

impl Engine {
    /// A chat's security code, from the keys its people's devices have right
    /// now: answered with a `security_code` event.
    pub(super) fn get_security_code(&self, chat: String) {
        let client = self.client.clone().filter(|_| self.connected);
        let (Some(client), Ok(peer)) = (client, chat.parse::<Jid>()) else {
            return self.emit.emit(&Event::SecurityCode {
                chat: &chat,
                code: "",
                why: "offline",
            });
        };
        let emit = self.emit.clone();
        tokio::spawn(async move {
            let version = code_version(client.ab_prop_enabled(CODE_BY_ID).await, &peer);
            let signal = client.signal();
            let asked = signal.security_code(&peer, version);
            let (code, why) = match tokio::time::timeout(CODE_WITHIN, asked).await {
                Ok(Ok(code)) => {
                    log::info!("security code: {version:?}");
                    (code, "")
                }
                Ok(Err(error)) => {
                    log::warn!(
                        "security code: {version:?} not made: {}",
                        code_error(&error)
                    );
                    (String::new(), why_no_code(&error))
                }
                Err(_) => {
                    log::warn!("security code: {version:?} not made in time");
                    (String::new(), "failed")
                }
            };
            emit.emit(&Event::SecurityCode {
                chat: &chat,
                code: &code,
                why,
            });
        });
    }

    pub(super) fn identity_changed(&mut self, change: &IdentityChange) {
        let chat = self.chat_id(&change.user);
        if self.is_me(&chat) {
            return;
        }
        // One on screen is no longer theirs.
        self.emit.emit(&Event::SecurityCodeChanged { chat: &chat });
        if !self.security_notices {
            return;
        }
        // Only a chat that has messages here gets the line, as WhatsApp.
        let Ok(Some((newest, _, _, newest_ts))) = self.store.newest_message(&chat) else {
            return;
        };
        let now = now();
        if newest.starts_with(SECURITY_ID) && now - newest_ts < SAME_CHANGE_SECONDS {
            return;
        }
        let name = self.store.person_name(&chat);
        let notice = Message {
            id: format!("{SECURITY_ID}{now}"),
            chat,
            ts: now,
            kind: "system".to_owned(),
            text: notice_text(&name),
            ..Message::default()
        };
        let _ = self.file(notice, false);
        self.emit_chats();
    }
}

fn notice_text(name: &str) -> String {
    format!("Your security code with {name} changed. Click to learn more.")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_code_is_the_one_their_phone_shows() {
        let number: Jid = "905551112233@s.whatsapp.net".parse().unwrap();
        let hidden: Jid = "123456789@lid".parse().unwrap();
        // As the server says; made from numbers when it says nothing.
        assert_eq!(code_version(None, &number), SecurityCodeVersion::V3);
        assert_eq!(code_version(Some(false), &number), SecurityCodeVersion::V3);
        assert_eq!(code_version(Some(true), &number), SecurityCodeVersion::V4);
        assert_eq!(code_version(None, &hidden), SecurityCodeVersion::V4);
        assert_eq!(code_version(Some(false), &hidden), SecurityCodeVersion::V4);
    }

    #[test]
    fn a_business_meta_answers_for_is_told_apart() {
        let hosted = SignalError::Unsupported("hosted account verification".into());
        let gone = SignalError::InvalidInput("a device identity key is unavailable".into());
        assert_eq!(why_no_code(&hosted), "business");
        assert_eq!(why_no_code(&gone), "failed");
    }

    #[test]
    fn notice_names_the_contact() {
        assert_eq!(
            super::notice_text("Ada"),
            "Your security code with Ada changed. Click to learn more."
        );
    }
}
