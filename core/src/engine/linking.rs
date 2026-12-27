//! Linking to the phone: by a code it scans, which comes by itself, or by one
//! typed on it, asked for with its number.

use super::*;
use whatsapp_rust::pair_code::{PairCodeError, PairCodeOptions, PairCodeRejection, PairError};

impl Engine {
    /// A code to type on the phone that has `number`. It comes as an event;
    /// why there is none, as another.
    pub(super) fn link_by_phone(&self, number: String) {
        let client = self
            .client
            .clone()
            .filter(|client| !self.connected && client.is_socket_connected());
        let Some(client) = client else {
            self.emit.emit(&Event::LinkCodeFailed { why: "offline" });
            return;
        };
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            // One asked for before would be in the way of this one.
            client.cancel_pair_code().await;
            let asked = PairCodeOptions {
                phone_number: number,
                ..Default::default()
            };
            if let Err(error) = client.pair_with_code(asked).await {
                // Not the error itself: it can have the number in it.
                let why = why_none(&error);
                log::warn!("no code to type on the phone: {why}");
                let _ = inputs.send(Input::LinkCodeFailed(why));
            }
        });
    }

    /// Back to the code to scan.
    pub(super) async fn link_by_code(&mut self) {
        if self.connected {
            return;
        }
        if self.codes_gone {
            self.restart_bot().await;
        } else if let Some(client) = self.client.clone() {
            tokio::spawn(async move { client.cancel_pair_code().await });
        }
    }

    /// No code came: with a new client, rather than when the old one would
    /// try again.
    pub(super) async fn link_again(&mut self) {
        let linked = self
            .client
            .as_ref()
            .is_some_and(|client| client.pn().is_some());
        if !linked {
            self.restart_bot().await;
        }
    }
}

/// Why there is no code to type, as the app tells apart what to do about it.
fn why_none(error: &PairError) -> &'static str {
    match error {
        PairError::PairCode(
            PairCodeError::PhoneNumberRequired
            | PairCodeError::PhoneNumberTooShort
            | PairCodeError::PhoneNumberNotInternational,
        ) => "number",
        _ => match error.rejection() {
            Some(PairCodeRejection::Unknown(_)) | None => "offline",
            // The server says the same of a number it doesn't know and of
            // one asked for too often.
            Some(_) => "refused",
        },
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_number_that_is_none_is_told_from_no_connection() {
        let short = PairError::PairCode(PairCodeError::PhoneNumberTooShort);
        assert_eq!(why_none(&short), "number");
    }
}
