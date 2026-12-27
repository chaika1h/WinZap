//! Polls, as WhatsApp's: the votes in them (sealed with the poll's secret,
//! each person's newest counting), and ours. An event's answers (going,
//! maybe, not going) are kept and counted the same way, as its "votes".

use super::*;
use wa::message::event_response_message::EventResponseType;

/// An event's answers, in the order its card shows them.
pub(super) const EVENT_ANSWERS: [&str; 3] = ["going", "maybe", "not_going"];

/// An answer as kept: none for one WhatsApp doesn't name.
fn answer_of(response: Option<EventResponseType>) -> Vec<String> {
    let answer = match response {
        Some(EventResponseType::GOING) => "going",
        Some(EventResponseType::MAYBE) => "maybe",
        Some(EventResponseType::NOT_GOING) => "not_going",
        _ => return Vec::new(),
    };
    vec![answer.to_owned()]
}

/// A person's other id (phone number for a private one, and the other way
/// round), as WhatsApp may have sealed an answer with either.
async fn other_id(client: &Client, jid: &Jid) -> Option<String> {
    let entry = client.get_lid_pn_entry(jid).await.ok()??;
    Some(if jid.server.is_lid_family() {
        format!("{}@s.whatsapp.net", entry.phone_number)
    } else {
        format!("{}@lid", entry.lid)
    })
}

impl Engine {
    /// A vote came (someone's, or ours from the phone): opened with the
    /// poll's secret, then counted.
    pub(super) fn poll_vote_came(
        &mut self,
        chat: &str,
        update: &wa::message::PollUpdateMessage,
        voter: &Jid,
        ours: bool,
        ts: i64,
    ) {
        let Some(poll) = update
            .poll_creation_message_key
            .as_option()
            .and_then(|key| key.id.clone())
        else {
            return;
        };
        let Some(vote) = update.vote.as_option() else {
            return;
        };
        let (Some(payload), Some(iv)) = (vote.enc_payload.clone(), vote.enc_iv.clone()) else {
            return;
        };
        let Some((options, secret, creator)) = self.poll_seal(chat, &poll) else {
            return;
        };
        let Some(client) = self.client.clone() else {
            return;
        };
        let voter_id = if ours {
            self.me.clone().unwrap_or_default()
        } else {
            self.chat_id(voter)
        };
        let voter = voter.clone();
        let chat = chat.to_owned();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let ciphertext = whatsapp_rust::PollVoteCiphertext {
                enc_payload: &payload,
                enc_iv: &iv,
            };
            match client
                .polls()
                .decrypt_vote_raw(ciphertext, &secret, &poll, &creator, &voter)
                .await
            {
                Ok(hashes) => {
                    let _ = inputs.send(Input::PollVote {
                        chat,
                        poll,
                        voter: voter_id,
                        options: content::voted_options(&options, &hashes),
                        ts,
                    });
                }
                Err(error) => log::info!("poll vote not opened: {error}"),
            }
        });
    }

    /// Our vote: the options picked now (none takes it back), sent sealed
    /// with the poll's secret; counted once WhatsApp has it.
    pub(super) fn vote_poll(&mut self, chat: String, id: String, options: Vec<String>) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = chat.parse::<Jid>() else {
            return;
        };
        let Some((known, secret, creator)) = self.poll_seal(&chat, &id) else {
            return self.error("You can't vote in this poll here");
        };
        let options: Vec<String> = options
            .into_iter()
            .filter(|option| known.contains(option))
            .collect();
        let me = self.me.clone().unwrap_or_default();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client
                .polls()
                .vote_raw(to, &id, &creator, &secret, &options)
                .await
            {
                Ok(_) => Input::PollVote {
                    chat,
                    poll: id,
                    voter: me,
                    options,
                    ts: now(),
                },
                Err(error) => Input::Error(format!("Couldn't send the vote: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// A vote opened (or ours sent): kept, and the poll's count shown again.
    pub(super) fn poll_voted(
        &mut self,
        chat: &str,
        poll: &str,
        voter: &str,
        options: &[String],
        ts: i64,
    ) {
        if self
            .store
            .set_poll_vote(chat, poll, voter, options, ts)
            .is_err()
        {
            return;
        }
        let Some(mut message) = self.store.message(chat, poll) else {
            return;
        };
        self.decorate(chat, std::slice::from_mut(&mut message));
        self.emit.emit(&Event::PollVotes {
            chat,
            id: poll,
            votes: &message.votes,
        });
    }

    /// A poll's options, its secret and who made it, from the poll as it came.
    fn poll_seal(&self, chat: &str, id: &str) -> Option<(Vec<String>, Vec<u8>, Jid)> {
        let original = self.store.original(chat, id).ok()??;
        let (options, secret) = content::poll_of(&original.proto)?;
        Some((options, secret, self.creator_of(chat, &original)?))
    }

    /// An event's secret and who made it, from the event as it came.
    fn event_seal(&self, chat: &str, id: &str) -> Option<(Vec<u8>, Jid)> {
        let original = self.store.original(chat, id).ok()??;
        let secret = content::event_secret(&original.proto)?;
        Some((secret, self.creator_of(chat, &original)?))
    }

    fn creator_of(&self, chat: &str, original: &crate::store::Original) -> Option<Jid> {
        let creator = if original.from_me {
            self.me.clone()?
        } else if original.sender.is_empty() {
            chat.to_owned()
        } else {
            original.sender.clone()
        };
        creator.parse::<Jid>().ok()
    }

    /// Someone's answer to an event (or ours, from the phone): opened with
    /// the event's secret, then counted.
    pub(super) fn event_answer_came(
        &mut self,
        chat: &str,
        answer: &wa::message::EncEventResponseMessage,
        responder: &Jid,
        ours: bool,
        ts: i64,
    ) {
        let Some(event) = answer
            .event_creation_message_key
            .as_option()
            .and_then(|key| key.id.clone())
        else {
            return;
        };
        let (Some(payload), Some(iv)) = (answer.enc_payload.clone(), answer.enc_iv.clone()) else {
            return;
        };
        let Some((secret, creator)) = self.event_seal(chat, &event) else {
            return;
        };
        let Some(client) = self.client.clone() else {
            return;
        };
        let responder_id = if ours {
            self.me.clone().unwrap_or_default()
        } else {
            self.chat_id(responder)
        };
        let responder = responder.to_non_ad();
        let creator = creator.to_non_ad();
        let chat = chat.to_owned();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            // Sealed with each person's phone number or private id: both
            // are tried, as WhatsApp Web does.
            let creators = [Some(creator.to_string()), other_id(&client, &creator).await];
            let responders = [
                Some(responder.to_string()),
                other_id(&client, &responder).await,
            ];
            for creator in creators.iter().flatten() {
                for responder in responders.iter().flatten() {
                    if let Ok(opened) =
                        whatsapp_rust::wacore::event::decrypt_event_response_with_secret(
                            &payload, &iv, &secret, &event, creator, responder,
                        )
                    {
                        let _ = inputs.send(Input::PollVote {
                            chat,
                            poll: event,
                            voter: responder_id,
                            options: answer_of(opened.response),
                            ts: opened.timestamp_ms.map(|ms| ms / 1000).unwrap_or(ts),
                        });
                        return;
                    }
                }
            }
            log::info!("event answer not opened");
        });
    }

    /// Our answer to an event: going, maybe or not going, sent sealed with
    /// its secret; counted once WhatsApp has it.
    pub(super) fn answer_event(&mut self, chat: String, id: String, answer: String) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = chat.parse::<Jid>() else {
            return;
        };
        let Some((secret, creator)) = self.event_seal(&chat, &id) else {
            return self.error("You can't respond to this event here");
        };
        let response = match answer.as_str() {
            "going" => EventResponseType::GOING,
            "maybe" => EventResponseType::MAYBE,
            "not_going" => EventResponseType::NOT_GOING,
            _ => return,
        };
        let me = self.me.clone().unwrap_or_default();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client
                .events()
                .respond_raw(to, &id, &creator, &secret, response, None)
                .await
            {
                Ok(_) => Input::PollVote {
                    chat,
                    poll: id,
                    voter: me,
                    options: vec![answer],
                    ts: now(),
                },
                Err(error) => Input::Error(format!("Couldn't send the answer: {error}")),
            };
            let _ = inputs.send(input);
        });
    }

    /// An event's answers that came with it in history, opened already.
    pub(super) fn keep_event_answers(
        &self,
        chat: &str,
        id: &str,
        web: &wa::WebMessageInfo,
        ts: i64,
    ) {
        for answer in &web.event_responses {
            let key = answer.event_response_message_key.as_option();
            let responder = if key.and_then(|key| key.from_me) == Some(true) {
                self.me.clone().unwrap_or_default()
            } else {
                key.and_then(|key| key.participant.as_deref().or(key.remote_jid.as_deref()))
                    .and_then(|id| id.parse::<Jid>().ok())
                    .map(|jid| self.chat_id(&jid))
                    .unwrap_or_default()
            };
            let Some(opened) = answer.event_response_message.as_option() else {
                continue;
            };
            if responder.is_empty() {
                continue;
            }
            let at = answer.timestamp_ms.map(|ms| ms / 1000).unwrap_or(ts);
            let _ = self
                .store
                .set_poll_vote(chat, id, &responder, &answer_of(opened.response), at);
        }
    }

    /// A poll's count, option by option: who picked each (by name; ours as
    /// "You"), from the votes kept.
    pub(super) fn poll_tally(
        &self,
        options: &[String],
        votes: &[(String, Vec<String>)],
    ) -> Vec<PollTally> {
        options
            .iter()
            .map(|option| {
                let mut tally = PollTally {
                    option: option.clone(),
                    ..PollTally::default()
                };
                for (voter, picked) in votes {
                    if picked.contains(option) {
                        if self.is_me(voter) {
                            tally.mine = true;
                        }
                        tally.voters.push(self.name_of(voter));
                    }
                }
                tally
            })
            .collect()
    }
}
