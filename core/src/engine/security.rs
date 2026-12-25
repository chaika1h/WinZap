//! WhatsApp's security notifications: when a contact's security code
//! changes (they reinstalled WhatsApp or changed phones), a line in their
//! chat says so, if the setting is on.

use super::{Engine, Message, now};
use whatsapp_rust::types::events::IdentityChange;

/// A second report of the same change (the server's and the one seen
/// while decrypting) within this many seconds adds nothing.
const SAME_CHANGE_SECONDS: i64 = 600;

/// The id our notice lines start with, so the app can open their dialog.
pub(super) const SECURITY_ID: &str = "security-";

impl Engine {
    pub(super) fn identity_changed(&mut self, change: &IdentityChange) {
        if !self.security_notices {
            return;
        }
        let chat = self.chat_id(&change.user);
        if self.is_me(&chat) {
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
    #[test]
    fn notice_names_the_contact() {
        assert_eq!(
            super::notice_text("Ada"),
            "Your security code with Ada changed. Click to learn more."
        );
    }
}
