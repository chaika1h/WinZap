//! Whose a call is, from its offer. The library tells of one that is over by
//! the time it gets here (WinZap was closed) as a missed call from whoever
//! called: not that it was a group's, nor that it had video. So each offer is
//! read before the library has it, and remembered. And a call filed under
//! somebody who turns out not to be whose it is goes where it belongs.

use tokio::sync::mpsc;
use whatsapp_rust::types::call::{CallAction, IncomingCall};
use whatsapp_rust::wacore::stanza::call::parse_call_stanza;
use whatsapp_rust::{Interception, OwnedNodeRef, StanzaInterceptor};

use super::calling::{CallInput, Offered};
use super::{Engine, Event, Input, now};
use crate::store::Call;

/// Reads the offers as they come in, and leaves them to the library.
pub(super) struct Offers(pub mpsc::UnboundedSender<Input>);

impl StanzaInterceptor for Offers {
    fn intercept(&self, node: &OwnedNodeRef) -> Interception {
        if node.tag() == "call"
            && let Ok(Some(call)) = parse_call_stanza(node.get())
            && matches!(
                call.action,
                CallAction::Offer { .. } | CallAction::OfferNotice { .. }
            )
        {
            let _ = self.0.send(Input::Call(CallInput::Offer(Box::new(call))));
        }
        Interception::Pass
    }
}

impl Engine {
    /// A call offered, live or while we were away: whose it is and what it
    /// is, remembered for whatever is said of it later.
    pub(super) fn offer_came(&mut self, call: &IncomingCall) -> Option<Offered> {
        let (call_id, creator, video, group) = match &call.action {
            CallAction::Offer {
                call_id,
                call_creator,
                caller_pn,
                is_video,
                group_jid,
                ..
            } => {
                // Whoever rings us, who may have been called into it themselves:
                // not always who began it.
                if let Some(pn) = caller_pn {
                    self.learn_alias(&call.from, pn);
                }
                (call_id, call_creator, *is_video, group_jid.as_ref())
            }
            // Says that it is a group's at most, not which.
            CallAction::OfferNotice {
                call_id,
                call_creator,
                is_video,
                ..
            } => (call_id, call_creator, *is_video, None),
            _ => return None,
        };
        let caller = self.chat_id(creator);
        // A group's call goes under the group; a few people's under who called.
        let offered = Offered {
            peer: group.map_or_else(|| caller.clone(), |jid| self.chat_id(jid)),
            caller,
            from_me: false,
            video,
            ts: call.timestamp.map_or_else(now, |at| at.as_secs()),
        };
        self.calls.remember_offered(call_id, offered.clone());
        Some(offered)
    }

    /// An offer, before the library has said what it makes of it.
    pub(super) fn offer_read(&mut self, call: &IncomingCall) {
        let Some(offered) = self.offer_came(call) else {
            return;
        };
        let notice = matches!(call.action, CallAction::OfferNotice { .. });
        log::info!(
            "a call offered{}: {}, {}{}{}",
            if notice { " (a notice)" } else { "" },
            if offered.video { "video" } else { "voice" },
            if offered.peer == offered.caller {
                "no group named"
            } else {
                "a group's"
            },
            if call.offline { ", kept for us" } else { "" },
            if call.call_ended { ", over" } else { "" },
        );
    }

    /// A call in Calls, as it is known now. Filed under somebody else before,
    /// its line in their chat goes: whether there was one.
    pub(super) fn keep_call(&mut self, call: &Call) -> bool {
        let before = self.store.call(&call.id).map(|kept| kept.peer);
        let _ = self.store.add_call(call);
        let Some(chat) = before.filter(|chat| *chat != call.peer) else {
            return false;
        };
        let line = [format!("call-{}", call.id)];
        if self.store.message(&chat, &line[0]).is_none()
            || self.store.remove_messages(&chat, &line).is_err()
        {
            return false;
        }
        self.emit.emit(&Event::Expired {
            chat: &chat,
            ids: &line,
        });
        self.chats_changed();
        true
    }

    /// The group a call is known to be in, whatever is said of it later.
    pub(super) fn group_of_call(&self, call_id: &str, kept: Option<&Call>) -> Option<String> {
        self.calls
            .offered(call_id)
            .map(|offered| &offered.peer)
            .into_iter()
            .chain(kept.map(|call| &call.peer))
            .find(|peer| peer.ends_with("@g.us"))
            .cloned()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use whatsapp_rust::NodeBuilder;
    use whatsapp_rust::wacore_binary::{marshal, util};

    #[test]
    fn a_groups_offer_is_read_and_left_to_the_library() {
        let (inputs, mut came) = mpsc::unbounded_channel();
        let offers = Offers(inputs);
        let mut read = |stanza: &'static str, action: &'static str| {
            let action = NodeBuilder::new(action)
                .attr("call-id", "AB")
                .attr("call-creator", "2@lid")
                .attr("group-jid", "1@g.us")
                .attr("is_call_ended", "1")
                .children([NodeBuilder::new("video").build()])
                .build();
            let node = NodeBuilder::new(stanza)
                .attr("id", "S")
                .attr("from", "2@lid")
                .attr("t", "1000")
                .attr("offline", "0")
                .children([action])
                .build();
            let packed = marshal::marshal(&node).unwrap();
            let bytes = util::unpack(&packed).unwrap().into_owned();
            let node = OwnedNodeRef::new(bytes).unwrap();
            assert_eq!(offers.intercept(&node), Interception::Pass);
            came.try_recv().ok()
        };
        let Some(Input::Call(CallInput::Offer(call))) = read("call", "offer") else {
            panic!("the offer is told of");
        };
        assert!(call.call_ended);
        let CallAction::Offer {
            group_jid,
            is_video,
            ..
        } = call.action
        else {
            panic!("an offer");
        };
        assert_eq!(group_jid.unwrap().to_string(), "1@g.us");
        assert!(is_video);
        assert!(read("call", "terminate").is_none());
        assert!(read("message", "offer").is_none());
    }
}
