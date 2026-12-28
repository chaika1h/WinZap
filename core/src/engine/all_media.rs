//! The Media window: the photos and videos, documents and links of every
//! chat, as WhatsApp's own shows them, a page at a time.

use super::*;

/// One of them, with who sent it and the chat it is in.
#[derive(Debug, Serialize)]
pub(super) struct MediaEntry {
    #[serde(flatten)]
    pub message: Message,
    pub chat_name: String,
}

impl Engine {
    #[allow(clippy::too_many_arguments)]
    pub(super) fn all_media(
        &self,
        tab: &str,
        kind: &str,
        skip: u32,
        limit: u32,
        order: &str,
        query: &str,
        locked: bool,
    ) {
        let wanted = crate::store::Wanted::new(query.trim());
        // Names, each looked up once a page.
        let mut senders: HashMap<String, String> = HashMap::new();
        let mut chats: HashMap<String, String> = HashMap::new();
        let mut matched = 0u32;
        let mut items = Vec::new();
        let mut more = false;
        let one = |mut message: Message| {
            let chat_name = chats
                .entry(message.chat.clone())
                .or_insert_with(|| self.store.chat_name(&message.chat))
                .clone();
            message.sender_name = if message.from_me {
                "You".to_owned()
            } else if message.sender.is_empty() {
                chat_name.clone()
            } else {
                senders
                    .entry(message.sender.clone())
                    .or_insert_with(|| self.name_of(&message.sender))
                    .clone()
            };
            if !wanted.is_empty() && !mentions(&message, &chat_name, &wanted) {
                return true;
            }
            matched += 1;
            if matched <= skip {
                return true;
            }
            if items.len() as u32 == limit {
                more = true;
                return false;
            }
            items.push(MediaEntry { message, chat_name });
            true
        };
        let result = self.store.each_attachment(tab, kind, order, locked, one);
        if let Err(error) = result {
            return self.error(&format!("Couldn't load the media: {error}"));
        }
        self.emit.emit(&Event::AllMedia {
            tab,
            kind,
            order,
            query,
            skip,
            items,
            more,
        });
    }
}

/// Whether the search's words are in who sent it, its chat, its caption,
/// its text (a link's message) or its file's name (a link's title).
fn mentions(message: &Message, chat_name: &str, wanted: &crate::store::Wanted) -> bool {
    [
        message.sender_name.as_str(),
        chat_name,
        message.caption.as_str(),
        message.text.as_str(),
        message.file_name.as_str(),
    ]
    .iter()
    .any(|field| wanted.is_in(field))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_search_looks_at_sender_chat_caption_text_and_file_name() {
        let message = Message {
            sender_name: "Defne".into(),
            caption: "Gezi notları".into(),
            file_name: "Plan-9.pdf".into(),
            text: "https://example.com".into(),
            ..Message::default()
        };
        let found =
            |query: &str, chat: &str| mentions(&message, chat, &crate::store::Wanted::new(query));
        for query in ["defne", "gezi", "plan-9", "example", "günün", "gunun"] {
            assert!(found(query, "GÜNÜN SÖZÜ"), "{query}");
        }
        assert!(!found("ali", "GÜNÜN SÖZÜ"));
        assert!(found("istanbul", "İSTANBUL GEZİSİ"));
    }
}
