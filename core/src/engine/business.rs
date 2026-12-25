//! A business's buttons, as WhatsApp shows them under its message: quick
//! replies, links, calls, codes to copy, and lists to pick from. They are
//! read from whichever kind of message carries them (buttons, a template,
//! an interactive message, a list), kept with the message for the
//! interface, and a press is answered as WhatsApp answers it: a reply of
//! the matching kind, quoting the message, with the button's id.

use super::*;
use serde_json::json;

/// One button under a business's message.
#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
pub(super) struct Button {
    pub id: String,
    pub text: String,
    /// "reply", "url", "call", "copy", or "list" (opens [`Buttons::list`]).
    pub kind: String,
    /// The address, number or code ("url", "call", "copy").
    #[serde(default)]
    pub value: String,
    /// A template button's place, which its reply says.
    #[serde(default)]
    pub index: u32,
}

/// A list to pick one row from, as a list or an interactive message has.
#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
pub(super) struct List {
    pub title: String,
    pub sections: Vec<ListSection>,
}

#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
pub(super) struct ListSection {
    pub title: String,
    pub rows: Vec<ListRow>,
}

#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
pub(super) struct ListRow {
    pub id: String,
    pub title: String,
    #[serde(default)]
    pub description: String,
}

/// A message's buttons, as kept with it (JSON) and sent to the interface.
#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
pub(super) struct Buttons {
    pub buttons: Vec<Button>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub list: Option<List>,
}

/// A business message's buttons; `None` when it has none.
pub(super) fn buttons_of(base: &wa::Message) -> Option<Buttons> {
    let mut found = Buttons::default();
    if let Some(message) = base.buttons_message.as_option() {
        for button in &message.buttons {
            let text = button
                .button_text
                .as_option()
                .and_then(|text| text.display_text.clone())
                .unwrap_or_default();
            if text.is_empty() {
                continue;
            }
            found.buttons.push(Button {
                id: button.button_id.clone().unwrap_or_default(),
                text,
                kind: "reply".to_owned(),
                ..Button::default()
            });
        }
    }
    if let Some(template) = base.template_message.as_option() {
        let hydrated = template
            .hydrated_template
            .as_option()
            .or(match &template.format {
                Some(wa::message::template_message::Format::HydratedFourRowTemplate(hydrated)) => {
                    Some(&**hydrated)
                }
                _ => None,
            });
        for button in hydrated
            .map(|hydrated| &hydrated.hydrated_buttons[..])
            .unwrap_or_default()
        {
            use wa::hydrated_template_button::HydratedButton;
            let index = button.index.unwrap_or(0);
            let (kind, id, text, value) = match &button.hydrated_button {
                Some(HydratedButton::QuickReplyButton(reply)) => (
                    "reply",
                    reply.id.clone().unwrap_or_default(),
                    reply.display_text.clone(),
                    String::new(),
                ),
                Some(HydratedButton::UrlButton(link)) => (
                    "url",
                    String::new(),
                    link.display_text.clone(),
                    link.url.clone().unwrap_or_default(),
                ),
                Some(HydratedButton::CallButton(call)) => (
                    "call",
                    String::new(),
                    call.display_text.clone(),
                    call.phone_number.clone().unwrap_or_default(),
                ),
                _ => continue,
            };
            let Some(text) = text.filter(|text| !text.is_empty()) else {
                continue;
            };
            found.buttons.push(Button {
                id,
                text,
                kind: kind.to_owned(),
                value,
                index,
            });
        }
    }
    if let Some(interactive) = base.interactive_message.as_option()
        && let Some(wa::message::interactive_message::InteractiveMessage::NativeFlowMessage(flow)) =
            &interactive.interactive_message
    {
        for button in &flow.buttons {
            let params: serde_json::Value = button
                .button_params_json
                .as_deref()
                .and_then(|json| serde_json::from_str(json).ok())
                .unwrap_or_default();
            let text_of = |key: &str| params[key].as_str().unwrap_or_default().to_owned();
            match button.name.as_deref().unwrap_or_default() {
                "quick_reply" => found.buttons.push(Button {
                    id: text_of("id"),
                    text: text_of("display_text"),
                    kind: "reply".to_owned(),
                    ..Button::default()
                }),
                "cta_url" => found.buttons.push(Button {
                    text: text_of("display_text"),
                    kind: "url".to_owned(),
                    value: text_of("url"),
                    ..Button::default()
                }),
                "cta_call" => found.buttons.push(Button {
                    text: text_of("display_text"),
                    kind: "call".to_owned(),
                    value: text_of("phone_number"),
                    ..Button::default()
                }),
                "cta_copy" => found.buttons.push(Button {
                    id: text_of("id"),
                    text: text_of("display_text"),
                    kind: "copy".to_owned(),
                    value: text_of("copy_code"),
                    ..Button::default()
                }),
                "single_select" => {
                    let list = List {
                        title: text_of("title"),
                        sections: params["sections"]
                            .as_array()
                            .map(|sections| {
                                sections
                                    .iter()
                                    .map(|section| ListSection {
                                        title: section["title"]
                                            .as_str()
                                            .unwrap_or_default()
                                            .to_owned(),
                                        rows: section["rows"]
                                            .as_array()
                                            .map(|rows| {
                                                rows.iter()
                                                    .map(|row| ListRow {
                                                        id: row["id"]
                                                            .as_str()
                                                            .unwrap_or_default()
                                                            .to_owned(),
                                                        title: row["title"]
                                                            .as_str()
                                                            .unwrap_or_default()
                                                            .to_owned(),
                                                        description: row["description"]
                                                            .as_str()
                                                            .unwrap_or_default()
                                                            .to_owned(),
                                                    })
                                                    .collect()
                                            })
                                            .unwrap_or_default(),
                                    })
                                    .collect()
                            })
                            .unwrap_or_default(),
                    };
                    found.buttons.push(Button {
                        text: if list.title.is_empty() {
                            "Select".to_owned()
                        } else {
                            list.title.clone()
                        },
                        kind: "list".to_owned(),
                        ..Button::default()
                    });
                    found.list = Some(list);
                }
                _ => {}
            }
        }
        found.buttons.retain(|button| !button.text.is_empty());
    }
    if let Some(list) = base.list_message.as_option() {
        let picked = List {
            title: list.button_text.clone().unwrap_or_default(),
            sections: list
                .sections
                .iter()
                .map(|section| ListSection {
                    title: section.title.clone().unwrap_or_default(),
                    rows: section
                        .rows
                        .iter()
                        .map(|row| ListRow {
                            id: row.row_id.clone().unwrap_or_default(),
                            title: row.title.clone().unwrap_or_default(),
                            description: row.description.clone().unwrap_or_default(),
                        })
                        .collect(),
                })
                .collect(),
        };
        found.buttons.push(Button {
            text: if picked.title.is_empty() {
                "Select".to_owned()
            } else {
                picked.title.clone()
            },
            kind: "list".to_owned(),
            ..Button::default()
        });
        found.list = Some(picked);
    }
    (!found.buttons.is_empty()).then_some(found)
}

/// The buttons as kept with the message (empty when none).
pub(super) fn buttons_json(base: &wa::Message) -> String {
    buttons_of(base)
        .and_then(|buttons| serde_json::to_string(&buttons).ok())
        .unwrap_or_default()
}

/// The answer to a press, as WhatsApp sends it: of the kind the message
/// was (a buttons, template, list or interactive reply), with the button's
/// id and words, quoting the message (`context`). `None` for a message
/// that has no such button.
pub(super) fn reply_to(
    original: &wa::Message,
    id: &str,
    text: &str,
    index: u32,
    context: wa::ContextInfo,
) -> Option<wa::Message> {
    use whatsapp_rust::waproto::protobuf::MessageField;
    let base = original.get_base_message();
    let mut reply = wa::Message::default();
    if base.buttons_message.is_set() {
        let mut answer = wa::message::ButtonsResponseMessage::default();
        answer.selected_button_id = Some(id.to_owned());
        answer.response = Some(
            wa::message::buttons_response_message::Response::SelectedDisplayText(text.to_owned()),
        );
        answer.r#type = Some(wa::message::buttons_response_message::Type::DISPLAY_TEXT);
        answer.context_info = MessageField::some(context);
        reply.buttons_response_message = MessageField::some(answer);
        return Some(reply);
    }
    if base.template_message.is_set() {
        let mut answer = wa::message::TemplateButtonReplyMessage::default();
        answer.selected_id = Some(id.to_owned());
        answer.selected_display_text = Some(text.to_owned());
        answer.selected_index = Some(index);
        answer.context_info = MessageField::some(context);
        reply.template_button_reply_message = MessageField::some(answer);
        return Some(reply);
    }
    if base.list_message.is_set() {
        let mut picked = wa::message::list_response_message::SingleSelectReply::default();
        picked.selected_row_id = Some(id.to_owned());
        let mut answer = wa::message::ListResponseMessage::default();
        answer.title = Some(text.to_owned());
        answer.list_type = Some(wa::message::list_response_message::ListType::SINGLE_SELECT);
        answer.single_select_reply = MessageField::some(picked);
        answer.context_info = MessageField::some(context);
        reply.list_response_message = MessageField::some(answer);
        return Some(reply);
    }
    if base.interactive_message.is_set() {
        // A row of its list, or a quick reply: the flow's answer names
        // which, with the id in its parameters, and the words as the body.
        let from_list = buttons_of(base)
            .and_then(|buttons| buttons.list)
            .is_some_and(|list| {
                list.sections
                    .iter()
                    .any(|section| section.rows.iter().any(|row| row.id == id))
            });
        let mut flow =
            wa::message::interactive_response_message::NativeFlowResponseMessage::default();
        flow.name = Some(
            if from_list {
                "single_select"
            } else {
                "quick_reply"
            }
            .to_owned(),
        );
        flow.params_json = Some(json!({ "id": id }).to_string());
        flow.version = Some(3);
        let mut body = wa::message::interactive_response_message::Body::default();
        body.text = Some(text.to_owned());
        body.format = Some(wa::message::interactive_response_message::body::Format::DEFAULT);
        let mut answer = wa::message::InteractiveResponseMessage::default();
        answer.body = MessageField::some(body);
        answer.interactive_response_message = Some(
            wa::message::interactive_response_message::InteractiveResponseMessage::NativeFlowResponseMessage(
                Box::new(flow),
            ),
        );
        answer.context_info = MessageField::some(context);
        reply.interactive_response_message = MessageField::some(answer);
        return Some(reply);
    }
    None
}

impl Engine {
    /// A business's button pressed (or a row of its list picked): the
    /// answer goes as WhatsApp's, quoting the message.
    pub(super) fn press_button(
        &mut self,
        chat: String,
        id: String,
        button: String,
        text: String,
        index: u32,
    ) {
        let Some(client) = self.client.clone() else {
            return self.error("Not connected to WhatsApp");
        };
        let Ok(to) = chat.parse::<Jid>() else {
            return;
        };
        let Some(original) = self.store.original(&chat, &id).ok().flatten() else {
            return self.error("That message isn't here any more");
        };
        let Some(message) = content::original_message(&original) else {
            return;
        };
        let Some(context) = self.quote(&chat, &id) else {
            return;
        };
        let Some(mut reply) = reply_to(&message, &button, &text, index, context) else {
            return self.error("That button can't be answered here");
        };
        let expiration = self.store.ephemeral(&chat);
        if expiration > 0 {
            use whatsapp_rust::wacore::proto_helpers::MessageExt as _;
            reply.set_ephemeral_expiration(expiration);
        }
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let input = match client.send_message(to, reply).await {
                Ok(sent) => content::sent_input(chat, &sent),
                Err(error) => Input::Error(format!("Answer not sent: {error}")),
            };
            let _ = inputs.send(input);
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_interactive_messages_buttons_and_list_are_read_and_answered_in_kind() {
        use whatsapp_rust::waproto::protobuf::MessageField;
        let mut flow = wa::message::interactive_message::NativeFlowMessage::default();
        for (name, params) in [
            ("quick_reply", r#"{"display_text":"✅ Evet","id":"yes"}"#),
            (
                "cta_url",
                r#"{"display_text":"Site","url":"https://a.example"}"#,
            ),
            (
                "single_select",
                r#"{"title":"Seç","sections":[{"title":"S","rows":[{"id":"r1","title":"Bir","description":"d"}]}]}"#,
            ),
        ] {
            let mut button =
                wa::message::interactive_message::native_flow_message::NativeFlowButton::default();
            button.name = Some(name.into());
            button.button_params_json = Some(params.into());
            flow.buttons.push(button);
        }
        let mut interactive = wa::message::InteractiveMessage::default();
        interactive.interactive_message = Some(
            wa::message::interactive_message::InteractiveMessage::NativeFlowMessage(Box::new(flow)),
        );
        let mut message = wa::Message::default();
        message.interactive_message = MessageField::some(interactive);
        let found = buttons_of(&message).unwrap();
        let kinds: Vec<(&str, &str)> = found
            .buttons
            .iter()
            .map(|b| (b.kind.as_str(), b.text.as_str()))
            .collect();
        assert_eq!(
            kinds,
            [("reply", "✅ Evet"), ("url", "Site"), ("list", "Seç")]
        );
        assert_eq!(found.buttons[1].value, "https://a.example");
        assert_eq!(found.list.as_ref().unwrap().sections[0].rows[0].id, "r1");

        let reply = reply_to(&message, "yes", "✅ Evet", 0, wa::ContextInfo::default()).unwrap();
        let answer = reply.interactive_response_message.as_option().unwrap();
        assert_eq!(
            answer.body.as_option().unwrap().text.as_deref(),
            Some("✅ Evet")
        );
        let Some(wa::message::interactive_response_message::InteractiveResponseMessage::NativeFlowResponseMessage(flow)) =
            &answer.interactive_response_message
        else {
            panic!("no flow answer");
        };
        assert_eq!(flow.name.as_deref(), Some("quick_reply"));
        assert_eq!(flow.params_json.as_deref(), Some(r#"{"id":"yes"}"#));
        let picked = reply_to(&message, "r1", "Bir", 0, wa::ContextInfo::default()).unwrap();
        let Some(wa::message::interactive_response_message::InteractiveResponseMessage::NativeFlowResponseMessage(flow)) =
            &picked.interactive_response_message.as_option().unwrap().interactive_response_message
        else {
            panic!("no flow answer");
        };
        assert_eq!(flow.name.as_deref(), Some("single_select"));
    }

    #[test]
    fn a_buttons_message_is_answered_with_the_pressed_buttons_id_and_words() {
        use whatsapp_rust::waproto::protobuf::MessageField;
        let mut buttons = wa::message::ButtonsMessage::default();
        let mut button = wa::message::buttons_message::Button::default();
        button.button_id = Some("ask".into());
        let mut label = wa::message::buttons_message::button::ButtonText::default();
        label.display_text = Some("Sorgula".into());
        button.button_text = MessageField::some(label);
        buttons.buttons.push(button);
        let mut message = wa::Message::default();
        message.buttons_message = MessageField::some(buttons);
        assert_eq!(buttons_of(&message).unwrap().buttons[0].text, "Sorgula");
        let reply = reply_to(&message, "ask", "Sorgula", 0, wa::ContextInfo::default()).unwrap();
        let answer = reply.buttons_response_message.as_option().unwrap();
        assert_eq!(answer.selected_button_id.as_deref(), Some("ask"));
    }
}
