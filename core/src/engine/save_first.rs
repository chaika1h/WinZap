//! Messages are in the archive before WhatsApp's server is told they arrived.
//!
//! Left to itself, the library confirms a message to the server as soon as it
//! decrypts it, and the server then drops it from the queue it keeps for this
//! device. One confirmed but not yet saved (still waiting in the engine's
//! queue) was gone for good if WinZap closed meanwhile: after waking from
//! sleep, with the engine held up, closing and opening WinZap again lost the
//! messages that came while it slept. With this hook the library waits for
//! the engine to save each batch first; one not saved in time stays on the
//! server and comes again on the next connection.

use super::*;

/// How long the library waits for a batch to be saved before leaving it on
/// the server for the next connection.
const SAVE_WAIT: Duration = Duration::from_secs(60);

/// At most this many saved messages wait for their event (it normally comes
/// right after): past it, the ones waiting are forgotten (saving again is
/// harmless, only slower).
const SAVED_KEPT: usize = 10_000;

/// Hands each batch to the engine, ahead of background work, and waits until
/// it is saved.
pub(super) struct SaveFirst(pub(super) mpsc::UnboundedSender<Input>);

#[async_trait::async_trait]
impl whatsapp_rust::InboundDurabilityHook for SaveFirst {
    async fn on_messages(
        &self,
        _client: Arc<Client>,
        batch: &[whatsapp_rust::types::events::InboundMessage],
    ) -> whatsapp_rust::HookResult {
        let (saved, wait) = tokio::sync::oneshot::channel();
        self.0
            .send(Input::Save {
                batch: batch.to_vec(),
                saved,
            })
            .map_err(|_| "the engine has stopped")?;
        match tokio::time::timeout(SAVE_WAIT, wait).await {
            Ok(Ok(Ok(()))) => Ok(()),
            Ok(Ok(Err(error))) => {
                log::warn!(
                    "{} message(s) not archived ({error}): left on the server",
                    batch.len()
                );
                Err(format!("not archived: {error}").into())
            }
            Ok(Err(_)) => Err("the engine stopped before saving".into()),
            Err(_) => {
                log::warn!(
                    "{} message(s) not saved in time: left on the server",
                    batch.len()
                );
                Err("not saved in time".into())
            }
        }
    }
}

/// Which message it is: ids are unique only within a chat and sender.
pub(super) fn key(info: &MessageInfo) -> (String, String, String) {
    (
        info.source.chat.to_string(),
        info.source.sender.to_string(),
        info.id.to_string(),
    )
}

impl Engine {
    /// Files a batch the library is holding its confirmation for, then lets
    /// it confirm. Saving one twice (the library hands a batch again after a
    /// crash) is harmless: a message already archived is left as it is.
    pub(super) fn save_first(
        &mut self,
        batch: &[whatsapp_rust::types::events::InboundMessage],
        saved: tokio::sync::oneshot::Sender<Result<(), String>>,
    ) {
        if self.saved_first.len() > SAVED_KEPT {
            self.saved_first.clear();
        }
        let mut changed = false;
        let mut failed: Option<String> = None;
        for inbound in batch {
            match self.ingest(&inbound.message, &inbound.info) {
                Ok(did_change) => {
                    changed |= did_change;
                    self.saved_first.insert(key(&inbound.info));
                }
                Err(error) => {
                    if failed.is_none() {
                        failed = Some(error);
                    }
                }
            }
        }
        if changed {
            self.chats_changed();
        }
        let _ = saved.send(match failed {
            Some(error) => Err(error),
            None => Ok(()),
        });
    }
}
