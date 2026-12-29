//! A call made from here, told to the phone once it is over. Nobody else
//! tells it: it hears nothing of a call with a person, and of a group's what
//! any of the group does, so that it lists ours as one that came in and
//! didn't ring. WhatsApp's own web client writes each call it made into the
//! history that an account's devices share (`WAWebCallLogSync`); so do we, in
//! the same form. A call taken here isn't told: it rang on the phone too.

use std::time::Duration;

use whatsapp_rust::Jid;
use whatsapp_rust::schemas::{self, IndexPart, Schema};
use whatsapp_rust::waproto::protobuf::MessageField;
use whatsapp_rust::waproto::whatsapp as wa;
use whatsapp_rust::waproto::whatsapp::call_log_record::{CallResult, CallType, ParticipantInfo};

use super::{Engine, now};
use crate::store::Call;

/// Not told (no connection, say): once more after so many seconds each.
const AGAIN: [u64; 3] = [5, 30, 120];

/// A call that somebody else placed is `1`.
const PLACED_BY_US: &str = "0";

/// What a call is kept under in the history: who placed it, its id, and
/// whether it came in. The library's own list of WhatsApp's actions has only
/// the action's name there, and it refuses to send more than is in its list:
/// with that one no call was ever told.
const KEPT_UNDER: Schema = {
    let mut schema = schemas::CALL_LOG;
    schema.index_parts = &[
        IndexPart::Literal { value: "call_log" },
        IndexPart::Jid {
            name: "callCreatorJid",
        },
        IndexPart::StringPart { name: "callId" },
        IndexPart::BoolString { name: "isIncoming" },
    ];
    schema
};

/// Who was asked into a group's call, and what became of it.
#[derive(Debug, Default)]
pub(super) struct Asked(Vec<(Jid, CallResult)>);

impl Asked {
    /// One of the call's people, as the server's roster has them now. Who
    /// was in it once was in it, whatever comes after.
    pub(super) fn is_now(&mut self, who: &Jid, state: &str) {
        let result = match state {
            "connected" => CallResult::CONNECTED,
            "rejected" => CallResult::REJECTED,
            _ => CallResult::MISSED,
        };
        let who = who.to_non_ad();
        match self.0.iter_mut().find(|(known, _)| *known == who) {
            Some((_, CallResult::CONNECTED)) => {}
            Some((_, kept)) => *kept = result,
            None => self.0.push((who, result)),
        }
    }

    /// Each of them, and whether they were in it.
    pub(super) fn were_in(&self) -> impl Iterator<Item = (&Jid, bool)> {
        self.0
            .iter()
            .map(|(who, result)| (who, *result == CallResult::CONNECTED))
    }
}

/// How the call went, as the history has it. `failed`: it never got so far
/// as to ring.
pub(super) fn result_of(call: &Call, failed: bool) -> CallResult {
    match call.result.as_str() {
        "answered" => CallResult::CONNECTED,
        "rejected" => CallResult::REJECTED,
        "cancelled" => CallResult::CANCELLED,
        _ if failed => CallResult::UNAVAILABLE,
        _ => CallResult::MISSED,
    }
}

/// A call we made (`creator` is us, as the call itself had it) and whom we
/// called, as the history's entry of it.
pub(super) fn record_of(
    call: &Call,
    creator: &Jid,
    result: CallResult,
    called: &[(Jid, CallResult)],
) -> wa::CallLogRecord {
    let mut record = wa::CallLogRecord::default();
    record.call_result = Some(result);
    // Only an answered one lasted.
    record.duration = (result == CallResult::CONNECTED).then_some(call.duration);
    record.start_time = Some(call.ts);
    record.is_incoming = Some(false);
    record.is_video = Some(call.video);
    record.is_call_link = Some(false);
    record.call_id = Some(call.id.clone());
    record.call_creator_jid = Some(creator.to_non_ad_string());
    record.group_jid = call.peer.ends_with("@g.us").then(|| call.peer.clone());
    record.participants = called
        .iter()
        .map(|(who, result)| {
            let mut one = ParticipantInfo::default();
            one.user_jid = Some(who.to_non_ad_string());
            one.call_result = Some(*result);
            one
        })
        .collect();
    record.call_type = Some(CallType::REGULAR);
    record
}

impl Engine {
    /// The call we made is over: told to the phone. `creator` and `person`
    /// are us and whom we called as the call itself had them; `asked` are a
    /// group's people.
    pub(super) fn tell_phone(
        &self,
        call: &Call,
        creator: &Jid,
        person: &Jid,
        asked: &Asked,
        failed: bool,
    ) {
        let Some(client) = self.client.clone() else {
            return;
        };
        let result = result_of(call, failed);
        let person = [(person.to_non_ad(), result)];
        let called = if call.peer.ends_with("@g.us") || !call.people.is_empty() {
            &asked.0[..]
        } else {
            &person[..]
        };
        let record = record_of(call, creator, result, called);
        let (creator, id) = (creator.to_non_ad_string(), call.id.clone());
        tokio::spawn(async move {
            let mut value = wa::SyncActionValue::default();
            value.timestamp = Some(now() * 1000);
            value.call_log_action = MessageField::some({
                let mut action = wa::sync_action_value::CallLogAction::default();
                action.call_log_record = MessageField::some(record);
                action
            });
            let mut waits = AGAIN.iter();
            loop {
                let told = client
                    .send_app_state_action(&KEPT_UNDER, &[&creator, &id, PLACED_BY_US], &value)
                    .await;
                let Err(error) = told else {
                    log::info!("the phone was told of the call made here: {result:?}");
                    return;
                };
                // Said each time: WinZap may be closed before the last.
                let Some(wait) = waits.next() else {
                    log::warn!("the phone wasn't told of the call made here: {error}");
                    return;
                };
                log::warn!(
                    "the phone wasn't told of the call made here, again in {wait} s: {error}"
                );
                tokio::time::sleep(Duration::from_secs(*wait)).await;
            }
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const US: &str = "100:7@lid";

    fn jid(id: &str) -> Jid {
        id.parse().unwrap()
    }

    fn call(peer: &str, result: &str, duration: i64) -> Call {
        Call {
            id: "AB".into(),
            peer: peer.into(),
            from_me: true,
            ts: 1000,
            duration,
            video: true,
            result: result.into(),
            ..Call::default()
        }
    }

    #[test]
    fn a_call_is_kept_under_who_placed_it_its_id_and_its_direction() {
        // The library asks for as many as there are after the name.
        assert!(matches!(
            KEPT_UNDER.index_parts,
            [
                IndexPart::Literal { value: "call_log" },
                IndexPart::Jid { .. },
                IndexPart::StringPart { .. },
                IndexPart::BoolString { .. },
            ]
        ));
        assert_eq!(KEPT_UNDER.name, schemas::CALL_LOG.name);
    }

    #[test]
    fn a_groups_call_names_the_group_and_who_was_in_it() {
        let mut asked = Asked::default();
        for (who, state) in [
            ("2:3@lid", "invited"),
            ("3@lid", "invited"),
            ("4@lid", "invited"),
            ("2@lid", "connected"),
            ("4@lid", "rejected"),
            // Gone before the end: in it all the same.
            ("2@lid", "disconnected"),
        ] {
            asked.is_now(&jid(who), state);
        }
        let were_in: Vec<_> = asked.were_in().map(|(_, was_in)| was_in).collect();
        assert_eq!(were_in, [true, false, false]);

        let call = call("1@g.us", "answered", 32);
        let record = record_of(&call, &jid(US), result_of(&call, false), &asked.0);
        assert_eq!(record.group_jid.as_deref(), Some("1@g.us"));
        assert_eq!(record.call_creator_jid.as_deref(), Some("100@lid"));
        assert_eq!(record.call_id.as_deref(), Some("AB"));
        assert_eq!(record.call_result, Some(CallResult::CONNECTED));
        assert_eq!((record.start_time, record.duration), (Some(1000), Some(32)));
        assert_eq!(
            (record.is_incoming, record.is_video),
            (Some(false), Some(true))
        );
        let people: Vec<_> = record
            .participants
            .iter()
            .map(|one| (one.user_jid.as_deref().unwrap(), one.call_result.unwrap()))
            .collect();
        assert_eq!(
            people,
            [
                ("2@lid", CallResult::CONNECTED),
                ("3@lid", CallResult::MISSED),
                ("4@lid", CallResult::REJECTED),
            ]
        );
    }

    #[test]
    fn a_call_nobody_took_didnt_last() {
        for (result, failed, told) in [
            ("missed", false, CallResult::MISSED),
            ("missed", true, CallResult::UNAVAILABLE),
            ("cancelled", false, CallResult::CANCELLED),
            ("rejected", false, CallResult::REJECTED),
        ] {
            let call = call("2@s.whatsapp.net", result, 0);
            let result = result_of(&call, failed);
            assert_eq!(result, told);
            let record = record_of(&call, &jid(US), result, &[(jid("2@lid"), result)]);
            assert_eq!(record.duration, None);
            assert_eq!(record.group_jid, None);
            assert_eq!(record.participants.len(), 1);
        }
    }
}
