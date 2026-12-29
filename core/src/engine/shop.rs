//! What a business sends beside words and buttons: a product, an order, a
//! photo over its words, cards to swipe through (their buttons are read in
//! business.rs), and what only the phone opens, such as a payment. Each is
//! kept with the message as the interface draws it; an order's lines are
//! asked of WhatsApp when it is opened.

use super::business::{Button, Buttons};
use super::*;

/// Money as WhatsApp writes it: thousandths, and the currency's code.
#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
pub(super) struct Money {
    pub amount: i64,
    pub currency: String,
}

impl Money {
    /// None for an amount that wasn't said, or can't be one.
    pub(super) fn of(amount: Option<i64>, currency: Option<&str>) -> Option<Self> {
        let amount = amount.filter(|amount| *amount > 0)?;
        Some(Self {
            amount,
            currency: clipped(currency.unwrap_or_default(), 8),
        })
    }

    /// WhatsApp's newer way: a value and what it is divided by.
    fn scaled(money: &wa::Money) -> Option<Self> {
        let offset = i64::from(money.offset.unwrap_or(1).max(1));
        let amount = money.value?.checked_mul(1000)?.checked_div(offset)?;
        Self::of(Some(amount), money.currency_code.as_deref())
    }

    /// The total in a payment button's own words
    /// (`{"total_amount":{"value":4510,"offset":100},"currency":"TRY"}`).
    pub(super) fn of_flow(params: &serde_json::Value) -> Option<Self> {
        let total = &params["total_amount"];
        let offset = total["offset"].as_i64().unwrap_or(1).max(1);
        let amount = total["value"]
            .as_i64()?
            .checked_mul(1000)?
            .checked_div(offset)?;
        Self::of(Some(amount), params["currency"].as_str())
    }
}

/// A product, as it was when it was sent.
#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
pub(super) struct Product {
    pub title: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub about: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub price: Option<Money>,
    /// What it costs now, when that is less.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub sale: Option<Money>,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub url: String,
    /// How many pictures the shop has of it; the message has the first.
    #[serde(default)]
    pub pictures: u32,
    /// What was written with it.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub note: String,
}

/// An order, before its lines are asked for.
#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
pub(super) struct Order {
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub title: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub note: String,
    pub items: u32,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub total: Option<Money>,
    /// "waiting", "accepted" or "declined"; empty when it isn't said.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub status: String,
}

/// What only the phone opens.
#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
pub(super) struct OnPhone {
    /// "request", "payment", "invite", "invoice", "catalog", "form",
    /// "stickers", "channel" or "unknown".
    pub what: String,
    /// What it is called: the catalog, the sticker pack, the channel.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub title: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub note: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub sum: Option<Money>,
}

/// One of the cards to swipe through.
#[derive(Debug, Default, Clone, Serialize, Deserialize, PartialEq)]
pub(super) struct Card {
    /// "image" or "video" over its words, or nothing.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub media: String,
    /// Its small preview (JPEG, base64), when it came with one.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub thumb: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub title: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub text: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub price: Option<Money>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub buttons: Vec<Button>,
}

/// WhatsApp takes ten cards; a few more than that are still drawn.
const MOST_CARDS: usize = 20;
/// A card's preview larger than this isn't one.
const MOST_THUMB: usize = 60 * 1024;
/// What is kept of a product's or an order's words.
const LONG: usize = 4000;

pub(super) fn clipped(text: &str, most: usize) -> String {
    text.trim().chars().take(most).collect()
}

fn text_of(text: &Option<String>, most: usize) -> String {
    clipped(text.as_deref().unwrap_or_default(), most)
}

// --- what a message carries -------------------------------------------------------

/// The interactive message in one, sent as itself or as a template.
pub(super) fn interactive(base: &wa::Message) -> Option<&wa::message::InteractiveMessage> {
    use wa::message::template_message::Format;
    base.interactive_message.as_option().or_else(|| {
        match &base.template_message.as_option()?.format {
            Some(Format::InteractiveMessageTemplate(interactive)) => Some(&**interactive),
            _ => None,
        }
    })
}

/// A template with its words written in.
pub(super) fn hydrated(
    base: &wa::Message,
) -> Option<&wa::message::template_message::HydratedFourRowTemplate> {
    use wa::message::template_message::Format;
    let template = base.template_message.as_option()?;
    template
        .hydrated_template
        .as_option()
        .or(match &template.format {
            Some(Format::HydratedFourRowTemplate(hydrated)) => Some(&**hydrated),
            _ => None,
        })
}

/// The file over a business's words.
pub(super) enum Attached<'a> {
    Image(&'a wa::message::ImageMessage),
    Video(&'a wa::message::VideoMessage),
    Document(&'a wa::message::DocumentMessage),
}

/// The photo, video or document a business's message has over its words.
pub(super) fn attached(base: &wa::Message) -> Option<Attached<'_>> {
    use wa::message::buttons_message::Header;
    use wa::message::template_message::hydrated_four_row_template::Title;
    if let Some(buttons) = base.buttons_message.as_option() {
        return match buttons.header.as_ref()? {
            Header::ImageMessage(image) => Some(Attached::Image(image)),
            Header::VideoMessage(video) => Some(Attached::Video(video)),
            Header::DocumentMessage(document) => Some(Attached::Document(document)),
            _ => None,
        };
    }
    if let Some(template) = hydrated(base) {
        return match template.title.as_ref()? {
            Title::ImageMessage(image) => Some(Attached::Image(image)),
            Title::VideoMessage(video) => Some(Attached::Video(video)),
            Title::DocumentMessage(document) => Some(Attached::Document(document)),
            _ => None,
        };
    }
    over(interactive(base)?)
}

/// The same of an interactive message, or of one of its cards.
fn over(message: &wa::message::InteractiveMessage) -> Option<Attached<'_>> {
    use wa::message::interactive_message::header::Media;
    match message.header.as_option()?.media.as_ref()? {
        Media::ImageMessage(image) => Some(Attached::Image(image)),
        Media::VideoMessage(video) => Some(Attached::Video(video)),
        Media::DocumentMessage(document) => Some(Attached::Document(document)),
        _ => None,
    }
}

/// The product an interactive message, or one of its cards, is about.
fn product_over(message: &wa::message::InteractiveMessage) -> Option<&wa::message::ProductMessage> {
    use wa::message::interactive_message::header::Media;
    match message.header.as_option()?.media.as_ref()? {
        Media::ProductMessage(product) => Some(&**product),
        _ => None,
    }
}

fn cards_of(base: &wa::Message) -> &[wa::message::InteractiveMessage] {
    use wa::message::interactive_message::InteractiveMessage;
    match interactive(base).and_then(|message| message.interactive_message.as_ref()) {
        Some(InteractiveMessage::CarouselMessage(carousel)) => {
            &carousel.cards[..carousel.cards.len().min(MOST_CARDS)]
        }
        _ => &[],
    }
}

/// An interactive message's own words, as three lines at most.
pub(super) fn words(message: &wa::message::InteractiveMessage) -> [Option<&str>; 4] {
    let header = message.header.as_option();
    [
        header.and_then(|header| header.title.as_deref()),
        header.and_then(|header| header.subtitle.as_deref()),
        message
            .body
            .as_option()
            .and_then(|body| body.text.as_deref()),
        message
            .footer
            .as_option()
            .and_then(|footer| footer.text.as_deref()),
    ]
}

// --- a product, an order, what the phone opens ------------------------------------

/// A message that is a card of its own, not words with buttons under them.
#[derive(Debug, Clone, PartialEq)]
pub(super) enum Shown {
    Product(Product),
    Order(Order),
    Phone(OnPhone),
}

impl Shown {
    pub(super) fn kind(&self) -> &'static str {
        match self {
            Self::Product(_) => "product",
            Self::Order(_) => "order",
            Self::Phone(_) => "phone",
        }
    }

    /// Its words in the chat list, a notification, a quote and the search:
    /// what it is, then what is written with it.
    pub(super) fn label(&self) -> String {
        let (label, rest) = match self {
            Self::Product(product) => {
                let title = if product.title.is_empty() {
                    "Product"
                } else {
                    &product.title
                };
                (format!("🛍 {title}"), vec![product.note.as_str()])
            }
            Self::Order(order) => (
                "🛒 Order".to_owned(),
                vec![order.title.as_str(), order.note.as_str()],
            ),
            Self::Phone(on_phone) => (
                match on_phone.what.as_str() {
                    "request" => "💳 Payment request",
                    "payment" => "💳 Payment",
                    "invite" => "💳 Payment invitation",
                    "invoice" => "🧾 Invoice",
                    "catalog" => "🛍 Catalog",
                    "form" => "📋 Form sent",
                    "stickers" => "🧩 Sticker pack",
                    "channel" => "📣 Channel invitation",
                    _ => "This message can't be shown here",
                }
                .to_owned(),
                vec![on_phone.title.as_str(), on_phone.note.as_str()],
            ),
        };
        let mut text = label;
        for line in rest.into_iter().filter(|line| !line.is_empty()) {
            text.push('\n');
            text.push_str(line);
        }
        text
    }

    /// Its picture: a small one, and the file it is a preview of.
    pub(super) fn picture(base: &wa::Message) -> Option<&wa::message::ImageMessage> {
        let product = product_message(base)?;
        product
            .product
            .as_option()
            .and_then(|product| product.product_image.as_option())
            .or_else(|| {
                product
                    .catalog
                    .as_option()
                    .and_then(|catalog| catalog.catalog_image.as_option())
            })
    }
}

fn product_message(base: &wa::Message) -> Option<&wa::message::ProductMessage> {
    base.product_message
        .as_option()
        .or_else(|| product_over(interactive(base)?))
}

fn product_of(message: &wa::message::ProductMessage, note: String) -> Option<Product> {
    let product = message.product.as_option()?;
    let currency = product.currency_code.as_deref();
    let price = Money::of(product.price_amount1000, currency);
    let sale = Money::of(product.sale_price_amount1000, currency).filter(|sale| {
        price
            .as_ref()
            .is_none_or(|price| sale.amount < price.amount)
    });
    Some(Product {
        title: text_of(&product.title, 300),
        about: text_of(&product.description, LONG),
        price,
        sale,
        url: text_of(&product.url, 2000),
        pictures: product.product_image_count.unwrap_or(0),
        note,
    })
}

fn joined(parts: &[Option<&str>]) -> String {
    parts
        .iter()
        .flatten()
        .map(|part| part.trim())
        .filter(|part| !part.is_empty())
        .collect::<Vec<_>>()
        .join("\n")
        .chars()
        .take(LONG)
        .collect()
}

/// What `base` is when it is a card of its own; None for words, with buttons
/// or without, and for anything that isn't a message to be read.
pub(super) fn shown(base: &wa::Message) -> Option<Shown> {
    let phone = |what: &str, title: String, note: String, sum: Option<Money>| {
        Some(Shown::Phone(OnPhone {
            what: what.to_owned(),
            title,
            note,
            sum,
        }))
    };
    if let Some(message) = product_message(base) {
        let note = match interactive(base) {
            Some(interactive) => joined(&words(interactive)),
            None => joined(&[message.body.as_deref(), message.footer.as_deref()]),
        };
        if let Some(product) = product_of(message, note.clone()) {
            return Some(Shown::Product(product));
        }
        let title = message
            .catalog
            .as_option()
            .map(|catalog| text_of(&catalog.title, 300))
            .unwrap_or_default();
        return phone("catalog", title, note, None);
    }
    if let Some(order) = base.order_message.as_option() {
        use wa::message::order_message::OrderStatus;
        return Some(Shown::Order(Order {
            title: text_of(&order.order_title, 300),
            note: text_of(&order.message, LONG),
            items: u32::try_from(order.item_count.unwrap_or(0)).unwrap_or(0),
            total: Money::of(order.total_amount1000, order.total_currency_code.as_deref()),
            status: match order.status {
                Some(OrderStatus::INQUIRY) => "waiting",
                Some(OrderStatus::ACCEPTED) => "accepted",
                Some(OrderStatus::DECLINED) => "declined",
                _ => "",
            }
            .to_owned(),
        }));
    }
    let note_in = |note: &whatsapp_rust::waproto::protobuf::MessageField<wa::Message>| {
        note.as_option()
            .and_then(content::describe)
            .map(|note| clipped(&note, LONG))
            .unwrap_or_default()
    };
    if let Some(request) = base.request_payment_message.as_option() {
        let sum = request
            .amount
            .as_option()
            .and_then(Money::scaled)
            .or_else(|| {
                Money::of(
                    request
                        .amount1000
                        .and_then(|amount| i64::try_from(amount).ok()),
                    request.currency_code_iso4217.as_deref(),
                )
            });
        return phone(
            "request",
            String::new(),
            note_in(&request.note_message),
            sum,
        );
    }
    if let Some(payment) = base.send_payment_message.as_option() {
        return phone(
            "payment",
            String::new(),
            note_in(&payment.note_message),
            None,
        );
    }
    if base.payment_invite_message.is_set() {
        return phone("invite", String::new(), String::new(), None);
    }
    if let Some(split) = base.split_payment_message.as_option() {
        return phone(
            "request",
            String::new(),
            text_of(&split.description, LONG),
            split.total_amount.as_option().and_then(Money::scaled),
        );
    }
    if let Some(invoice) = base.invoice_message.as_option() {
        return phone("invoice", String::new(), text_of(&invoice.note, LONG), None);
    }
    if let Some(pack) = base.sticker_pack_message.as_option() {
        return phone(
            "stickers",
            text_of(&pack.name, 300),
            text_of(&pack.caption, LONG),
            None,
        );
    }
    if let Some(invite) = base.newsletter_admin_invite_message.as_option() {
        return phone(
            "channel",
            text_of(&invite.newsletter_name, 300),
            text_of(&invite.caption, LONG),
            None,
        );
    }
    // A form filled in on the phone: its answer has no words of its own, or
    // a "Sent" nobody wrote.
    if let Some(answer) = base.interactive_response_message.as_option() {
        use wa::message::interactive_response_message::InteractiveResponseMessage;
        if let Some(InteractiveResponseMessage::NativeFlowResponseMessage(flow)) =
            &answer.interactive_response_message
            && business::is_form(flow.name.as_deref().unwrap_or_default())
        {
            return phone("form", String::new(), String::new(), None);
        }
    }
    // One with buttons only the phone has, and not a word.
    if let Some(message) = interactive(base)
        && joined(&words(message)).is_empty()
        && attached(base).is_none()
        && cards_of(base).is_empty()
    {
        use wa::message::interactive_message::InteractiveMessage;
        let (what, sum) = match &message.interactive_message {
            Some(
                InteractiveMessage::ShopStorefrontMessage(_)
                | InteractiveMessage::CollectionMessage(_),
            ) => ("catalog", None),
            _ => match business::buttons_of(base).map(|found| found.buttons) {
                // Buttons WinZap has: they stand under what they came with.
                Some(buttons) if buttons.iter().any(|button| button.kind != "phone") => {
                    return None;
                }
                Some(buttons) if buttons.iter().any(|button| button.value == "pay") => (
                    "request",
                    buttons.iter().find_map(|button| button.sum.clone()),
                ),
                Some(buttons) if buttons.iter().any(|button| button.value == "catalog") => {
                    ("catalog", None)
                }
                _ => ("unknown", None),
            },
        };
        return phone(what, String::new(), String::new(), sum);
    }
    if base.highly_structured_message.is_set()
        || base.event_invite_message.is_set()
        || base.payment_reminder_message.is_set()
        || base.payment_details_message.is_set()
        || base.request_location_message.is_set()
        || base.rich_response_message.is_set()
        || base.poll_result_snapshot_message.is_set()
        || base.poll_result_snapshot_message_v3.is_set()
        || base.instant_image_message.is_set()
        || base.instant_video_message.is_set()
        || base.music_message.is_set()
    {
        return phone("unknown", String::new(), String::new(), None);
    }
    None
}

/// A message of a kind that came after this WinZap: nothing in it is known,
/// so nothing of it could be read. WhatsApp says as much in its place; left
/// out, it would never be known to have come.
pub(super) fn unread(message: &wa::Message) -> Option<Message> {
    // One that hands over a group's key, say, isn't empty: it is told by what
    // is written of it, where a part that is there but empty shows too.
    let mut rest = message.get_base_message().clone();
    rest.message_context_info = Default::default();
    if !rest.encode_to_vec().is_empty() {
        return None;
    }
    let unknown = OnPhone {
        what: "unknown".to_owned(),
        ..Default::default()
    };
    let card = Shown::Phone(unknown.clone());
    Some(Message {
        text: card.label(),
        kind: card.kind().to_owned(),
        buttons: serde_json::to_string(&Buttons {
            phone: Some(unknown),
            ..Default::default()
        })
        .unwrap_or_default(),
        proto: message.encode_to_vec(),
        ..Message::default()
    })
}

// --- the cards ---------------------------------------------------------------------

/// The cards to swipe through; none for any other message.
pub(super) fn deck(base: &wa::Message) -> Vec<Card> {
    cards_of(base)
        .iter()
        .map(|card| {
            let words = words(card);
            let product = product_over(card);
            let about = product.and_then(|product| product_of(product, String::new()));
            let (media, thumb) = match (over(card), product) {
                (Some(Attached::Image(image)), _) => ("image", image.jpeg_thumbnail.as_deref()),
                (Some(Attached::Video(video)), _) => ("video", video.jpeg_thumbnail.as_deref()),
                (_, Some(product)) => product
                    .product
                    .as_option()
                    .and_then(|product| product.product_image.as_option())
                    .map_or(("", None), |image| {
                        ("image", image.jpeg_thumbnail.as_deref())
                    }),
                _ => ("", None),
            };
            Card {
                media: media.to_owned(),
                thumb: thumb
                    .filter(|thumb| {
                        !thumb.is_empty()
                            && thumb.len() <= MOST_THUMB
                            && crate::shape::known_and_bearable(
                                thumb,
                                crate::shape::MOST_PREVIEW_PIXELS,
                            )
                    })
                    .map(|thumb| {
                        use base64::Engine as _;
                        base64::engine::general_purpose::STANDARD.encode(thumb)
                    })
                    .unwrap_or_default(),
                title: words[0]
                    .map(|title| clipped(title, 300))
                    .filter(|title| !title.is_empty())
                    .or_else(|| about.as_ref().map(|product| product.title.clone()))
                    .unwrap_or_default(),
                text: joined(&words[1..]),
                price: about.and_then(|product| product.sale.or(product.price)),
                buttons: business::flow_buttons(card).0,
            }
        })
        .collect()
}

/// Between a message's id and the number of its card, where a card's file is
/// asked for; WhatsApp's ids are letters and digits.
const CARD: char = '#';

/// The message and the card an id asked for names ("3EB0…#2").
pub(super) fn card_named(id: &str) -> Option<(&str, usize)> {
    let (message, card) = id.split_once(CARD)?;
    Some((message, card.parse().ok()?))
}

/// The file over one of a message's cards, as its kind and its encoding.
pub(super) fn card_file(proto: &[u8], card: usize) -> Option<(&'static str, Vec<u8>)> {
    let message = wa::Message::decode_from_slice(proto).ok()?;
    let card = cards_of(message.get_base_message()).get(card)?;
    match over(card) {
        Some(Attached::Image(image)) => Some(("image", image.encode_to_vec())),
        Some(Attached::Video(video)) => Some(("video", video.encode_to_vec())),
        _ => product_over(card)?
            .product
            .as_option()?
            .product_image
            .as_option()
            .map(|image| ("image", image.encode_to_vec())),
    }
}

/// The card an answer was given on, as its quote shows it: its words and its
/// small picture. The message quoted is all of them.
pub(super) fn answered_card(
    answer: &wa::Message,
    quoted: &wa::Message,
) -> Option<(String, Vec<u8>)> {
    let cards = cards_of(quoted.get_base_message());
    if cards.is_empty() {
        return None;
    }
    let card = if let Some(reply) = answer.template_button_reply_message.as_option() {
        cards.get(reply.selected_carousel_card_index? as usize)?
    } else {
        use wa::message::interactive_response_message::InteractiveResponseMessage;
        let InteractiveResponseMessage::NativeFlowResponseMessage(flow) = answer
            .interactive_response_message
            .as_option()?
            .interactive_response_message
            .as_ref()?
        else {
            return None;
        };
        let params: serde_json::Value = serde_json::from_str(flow.params_json.as_deref()?).ok()?;
        let id = params["id"].as_str().filter(|id| !id.is_empty())?;
        let mut found = cards.iter().filter(|card| {
            business::flow_buttons(card)
                .0
                .iter()
                .any(|button| button.id == id)
        });
        // The same id on every card says nothing of which.
        let one = found.next()?;
        if found.next().is_some() {
            return None;
        }
        one
    };
    let mut words = words(card).into_iter().flatten().map(str::trim);
    let text = clipped(words.find(|line| !line.is_empty())?, 300);
    let thumb = match over(card) {
        Some(Attached::Image(image)) => image.jpeg_thumbnail.clone(),
        Some(Attached::Video(video)) => video.jpeg_thumbnail.clone(),
        _ => None,
    };
    Some((text, thumb.unwrap_or_default()))
}

// --- an order's lines --------------------------------------------------------------

/// One line of an order.
#[derive(Debug, Default, Clone, Serialize, PartialEq)]
pub(super) struct OrderLine {
    pub name: String,
    pub count: u32,
    /// What one of it costs.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub price: Option<Money>,
    /// "Blue, Large": the one chosen of a product's kinds.
    pub choice: String,
    #[serde(skip)]
    pub picture: String,
}

/// An order longer than this is cut: it is a list to look at.
const MOST_LINES: usize = 100;
/// A line's picture is about 100 pixels across.
const MOST_PICTURE: u64 = 300 * 1024;

/// Whether an order's picture is on WhatsApp's own servers: nothing else is
/// asked for what a message only names.
fn on_whatsapp(url: &str) -> bool {
    let Some(rest) = url.strip_prefix("https://") else {
        return false;
    };
    let host = rest.split(['/', '?', '#']).next().unwrap_or_default();
    host.strip_suffix(".whatsapp.net").is_some_and(|name| {
        !name.is_empty()
            && name
                .bytes()
                .all(|byte| byte.is_ascii_alphanumeric() || matches!(byte, b'-' | b'.'))
    })
}

fn picture(url: &str) -> Option<Vec<u8>> {
    if !on_whatsapp(url) {
        return None;
    }
    let config = ureq::Agent::config_builder()
        .timeout_global(Some(Duration::from_secs(15)))
        .max_redirects(0)
        .https_only(true)
        .build();
    let mut answer = link_preview::public_agent(config).get(url).call().ok()?;
    let bytes = answer
        .body_mut()
        .with_config()
        .limit(MOST_PICTURE)
        .read_to_vec()
        .ok()?;
    crate::shape::known_and_bearable(&bytes, crate::shape::MOST_PREVIEW_PIXELS).then_some(bytes)
}

/// The message a card's downloaded file is of, by the file's name: it is
/// named as a message's own ("905…_3EB0…_2.jpg"), with the card after it.
pub(super) fn card_file_of(name: &str) -> Option<&str> {
    let (message, card) = name.split('.').next()?.rsplit_once('_')?;
    (card.len() <= 2 && !card.is_empty() && card.bytes().all(|byte| byte.is_ascii_digit()))
        .then_some(message)
}

impl Engine {
    /// The file over one of a message's cards, for its download; and where
    /// it is, once it came: the archive has a place for one file a message.
    pub(super) fn card_media(
        &self,
        chat: &str,
        id: &str,
        card: usize,
    ) -> Option<(String, Vec<u8>, String)> {
        let original = self.store.original(chat, id).ok()??;
        let (kind, media) = card_file(&original.proto, card)?;
        let stem = file_stem(chat, &format!("{id}{CARD}{card}"));
        let folder = self.dir.join("media");
        let saved = ["jpg", "png", "webp", "gif", "mp4", "mov", "3gp", "webm"]
            .iter()
            .map(|extension| folder.join(format!("{stem}.{extension}")))
            .find(|path| path.is_file())
            .map(|path| path.to_string_lossy().into_owned())
            .unwrap_or_default();
        Some((kind.to_owned(), media, saved))
    }

    /// An order's lines, from WhatsApp: the message only says how many there
    /// are, and the word that lets them be read. Their pictures after them.
    pub(super) fn get_order(&mut self, chat: String, id: String) {
        let order = self
            .store
            .original(&chat, &id)
            .ok()
            .flatten()
            .and_then(|original| content::original_message(&original))
            .and_then(|message| {
                message
                    .get_base_message()
                    .order_message
                    .as_option()
                    .cloned()
            });
        let asked = order.and_then(|order| {
            let seller = order.seller_jid.as_deref()?.parse::<Jid>().ok()?;
            Some((seller, order.order_id?, order.token?))
        });
        let failed = |engine: &Self, why: &str| {
            engine.emit.emit(&Event::OrderFailed {
                chat: &chat,
                id: &id,
                why,
            });
        };
        let Some((seller, order, token)) = asked else {
            return failed(self, "gone");
        };
        let Some(client) = self.client.clone() else {
            return failed(self, "offline");
        };
        let emit = self.emit.clone();
        tokio::spawn(async move {
            let found = match client.business().get_order(&seller, &order, &token).await {
                Ok(found) => found,
                Err(error) => {
                    log::info!("an order could not be read: {error}");
                    return emit.emit(&Event::OrderFailed {
                        chat: &chat,
                        id: &id,
                        why: "failed",
                    });
                }
            };
            let lines: Vec<OrderLine> = found
                .products
                .iter()
                .take(MOST_LINES)
                .map(|line| OrderLine {
                    name: text_of(&line.name, 300),
                    count: u32::try_from(line.quantity.unwrap_or(1)).unwrap_or(1),
                    price: line.price.as_ref().and_then(|price| {
                        Money::of(Some(price.amount_1000), price.currency.as_deref())
                    }),
                    choice: line
                        .variant_properties
                        .iter()
                        .filter_map(|kind| kind.value.as_deref())
                        .map(|value| clipped(value, 100))
                        .collect::<Vec<_>>()
                        .join(", "),
                    picture: line
                        .images
                        .first()
                        .and_then(|image| image.request_image_url.clone())
                        .unwrap_or_default(),
                })
                .collect();
            let total = found
                .price_details
                .as_ref()
                .and_then(|price| price.total.as_ref())
                .and_then(|total| Money::of(Some(total.amount_1000), total.currency.as_deref()));
            emit.emit(&Event::Order {
                chat: &chat,
                id: &id,
                lines: &lines,
                total: total.as_ref(),
            });
            for (line, url) in lines
                .into_iter()
                .map(|line| line.picture)
                .enumerate()
                .filter(|(_, url)| !url.is_empty())
            {
                let Ok(Some(bytes)) = tokio::task::spawn_blocking(move || picture(&url)).await
                else {
                    continue;
                };
                use base64::Engine as _;
                emit.emit(&Event::OrderPicture {
                    chat: &chat,
                    id: &id,
                    line,
                    picture: &base64::engine::general_purpose::STANDARD.encode(bytes),
                });
            }
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use wa::message::interactive_message::InteractiveMessage as Body;
    use whatsapp_rust::waproto::protobuf::MessageField;

    fn flow(buttons: &[(&str, &str)]) -> Body {
        let mut flow = wa::message::interactive_message::NativeFlowMessage::default();
        for (name, params) in buttons {
            let mut button =
                wa::message::interactive_message::native_flow_message::NativeFlowButton::default();
            button.name = Some((*name).into());
            button.button_params_json = Some((*params).into());
            flow.buttons.push(button);
        }
        Body::NativeFlowMessage(Box::new(flow))
    }

    fn image(thumb: &[u8]) -> wa::message::ImageMessage {
        let mut image = wa::message::ImageMessage::default();
        image.mimetype = Some("image/jpeg".into());
        image.media_key = Some(vec![7; 32]);
        image.jpeg_thumbnail = Some(thumb.to_vec());
        (image.width, image.height) = (Some(800), Some(600));
        image
    }

    /// Words, a photo over them when `picture` is one, and what is under them.
    fn said(text: &str, picture: Option<&[u8]>, under: Body) -> wa::message::InteractiveMessage {
        use wa::message::interactive_message as parts;
        let mut message = wa::message::InteractiveMessage::default();
        if let Some(thumb) = picture {
            let mut header = parts::Header::default();
            header.media = Some(parts::header::Media::ImageMessage(Box::new(image(thumb))));
            message.header = MessageField::some(header);
        }
        if !text.is_empty() {
            let mut body = parts::Body::default();
            body.text = Some(text.into());
            message.body = MessageField::some(body);
        }
        message.interactive_message = Some(under);
        message
    }

    fn sent(interactive: wa::message::InteractiveMessage) -> wa::Message {
        let mut message = wa::Message::default();
        message.interactive_message = MessageField::some(interactive);
        message
    }

    /// The same, as a business's template is sent.
    fn as_template(interactive: wa::message::InteractiveMessage) -> wa::Message {
        use wa::message::template_message::Format;
        let mut template = wa::message::TemplateMessage::default();
        template.format = Some(Format::InteractiveMessageTemplate(Box::new(interactive)));
        let mut message = wa::Message::default();
        message.template_message = MessageField::some(template);
        message
    }

    fn two_cards(second_id: &str) -> wa::message::InteractiveMessage {
        let mut deck = wa::message::interactive_message::CarouselMessage::default();
        for (text, thumb, id) in [("Tent", b"one", "tent"), ("Lamp", b"two", second_id)] {
            let ask = format!(r#"{{"display_text":"I want it","id":"{id}"}}"#);
            deck.cards.push(said(
                text,
                Some(thumb),
                flow(&[
                    ("quick_reply", &ask),
                    (
                        "cta_url",
                        r#"{"display_text":"Site","url":"https://a.example"}"#,
                    ),
                ]),
            ));
        }
        said("New this week", None, Body::CarouselMessage(Box::new(deck)))
    }

    fn kept(message: &wa::Message) -> Buttons {
        serde_json::from_str(&business::buttons_json(message.get_base_message())).unwrap()
    }

    #[test]
    fn cards_come_with_their_words_and_buttons_and_a_file_each() {
        for message in [sent(two_cards("lamp")), as_template(two_cards("lamp"))] {
            let shown = content::content(&message).unwrap();
            assert_eq!(
                (shown.kind.as_str(), shown.text.as_str()),
                ("text", "New this week")
            );
            let deck = kept(&message).deck;
            assert_eq!(deck.len(), 2);
            assert_eq!(
                (deck[1].media.as_str(), deck[1].text.as_str()),
                ("image", "Lamp")
            );
            let kinds: Vec<&str> = deck[1].buttons.iter().map(|b| b.kind.as_str()).collect();
            assert_eq!(kinds, ["reply", "url"]);
            let (kind, file) = card_file(&shown.proto, 1).unwrap();
            assert_eq!(kind, "image");
            let file = wa::message::ImageMessage::decode_from_slice(&file).unwrap();
            assert_eq!(file.jpeg_thumbnail.as_deref(), Some(&b"two"[..]));
            assert!(card_file(&shown.proto, 2).is_none());
        }
        assert_eq!(card_named("3EB0AB#2"), Some(("3EB0AB", 2)));
        assert_eq!(card_named("3EB0AB"), None);
        assert_eq!(
            card_file_of("905551112233_s_whatsapp_net_3EB0AB_2.jpg"),
            Some("905551112233_s_whatsapp_net_3EB0AB")
        );
        assert_eq!(card_file_of("905551112233_s_whatsapp_net_3EB0AB.jpg"), None);
    }

    #[test]
    fn an_answer_on_a_card_says_which_and_quotes_that_one() {
        let answered = |message: &wa::Message, id: &str, card: u32| {
            let mut context = wa::ContextInfo::default();
            context.stanza_id = Some("3EB0AB".into());
            context.quoted_message = MessageField::some(message.clone());
            let reply = business::reply_to(message, id, "I want it", 0, Some(card), context);
            (
                content::content(reply.as_ref().unwrap()).unwrap(),
                reply.unwrap(),
            )
        };
        let (shown, reply) = answered(&as_template(two_cards("lamp")), "lamp", 1);
        let template = reply.template_button_reply_message.as_option().unwrap();
        assert_eq!(template.selected_carousel_card_index, Some(1));
        assert_eq!(
            (
                shown.quote_text.as_str(),
                shown.quote_kind.as_str(),
                &shown.quote_thumb[..]
            ),
            ("Lamp", "image", &b"two"[..])
        );
        // Not a template: only its button's id tells which card it was.
        let (shown, _) = answered(&sent(two_cards("lamp")), "lamp", 1);
        assert_eq!(shown.quote_text, "Lamp");
        let (shown, _) = answered(&sent(two_cards("tent")), "tent", 1);
        assert_eq!(shown.quote_text, "New this week");
    }

    #[test]
    fn a_businesss_photo_is_a_photo_with_its_words_under_it() {
        use wa::message::template_message as parts;
        let mut hydrated = parts::HydratedFourRowTemplate::default();
        hydrated.hydrated_content_text = Some("Summer camp".into());
        hydrated.hydrated_footer_text = Some("Write STOP to stop".into());
        hydrated.title = Some(parts::hydrated_four_row_template::Title::ImageMessage(
            Box::new(image(b"lake")),
        ));
        let mut template = wa::message::TemplateMessage::default();
        template.hydrated_template = MessageField::some(hydrated);
        let mut message = wa::Message::default();
        message.template_message = MessageField::some(template);
        let shown = content::content(&message).unwrap();
        assert_eq!(shown.kind, "image");
        assert_eq!(shown.caption, "Summer camp\nWrite STOP to stop");
        assert!(shown.text.starts_with("📷 Photo Summer camp"));
        assert_eq!((shown.width, shown.height), (800, 600));
        assert_eq!(
            wa::message::ImageMessage::decode_from_slice(&shown.media)
                .unwrap()
                .media_key,
            Some(vec![7; 32])
        );
        assert_eq!(
            content::quoted_media(&message),
            ("image".to_owned(), b"lake".to_vec())
        );
    }

    #[test]
    fn a_product_has_its_price_and_picture() {
        let mut product = wa::message::product_message::ProductSnapshot::default();
        product.product_image = MessageField::some(image(b"tent"));
        product.title = Some("Tent".into());
        product.description = Some("Two people".into());
        product.currency_code = Some("TRY".into());
        product.price_amount1000 = Some(3_490_000);
        product.sale_price_amount1000 = Some(2_990_000);
        product.product_image_count = Some(4);
        let mut offered = wa::message::ProductMessage::default();
        offered.product = MessageField::some(product);
        offered.body = Some("The one you asked about".into());
        let mut message = wa::Message::default();
        message.product_message = MessageField::some(offered.clone());
        let shown = content::content(&message).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.text.as_str()),
            ("product", "🛍 Tent\nThe one you asked about")
        );
        assert_eq!(shown.thumb, b"tent");
        assert!(wa::message::ImageMessage::decode_from_slice(&shown.media).is_ok());
        let product = kept(&message).product.unwrap();
        assert_eq!(product.price.unwrap().amount, 3_490_000);
        assert_eq!(product.sale.unwrap().amount, 2_990_000);
        assert_eq!(product.pictures, 4);

        // A catalog alone: the phone's.
        offered.product = MessageField::none();
        let mut catalog = wa::message::product_message::CatalogSnapshot::default();
        catalog.title = Some("Camp shop".into());
        offered.catalog = MessageField::some(catalog);
        message.product_message = MessageField::some(offered);
        let phone = kept(&message).phone.unwrap();
        assert_eq!(
            (phone.what.as_str(), phone.title.as_str()),
            ("catalog", "Camp shop")
        );
    }

    #[test]
    fn an_order_says_how_much_and_how_it_goes() {
        let mut order = wa::message::OrderMessage::default();
        order.item_count = Some(3);
        order.total_amount1000 = Some(4_510_000);
        order.total_currency_code = Some("TRY".into());
        order.status = Some(wa::message::order_message::OrderStatus::ACCEPTED);
        order.message = Some("I would like these".into());
        order.thumbnail = Some(b"small".to_vec());
        let mut message = wa::Message::default();
        message.order_message = MessageField::some(order);
        let shown = content::content(&message).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.text.as_str(), &shown.thumb[..]),
            ("order", "🛒 Order\nI would like these", &b"small"[..])
        );
        let order = kept(&message).order.unwrap();
        assert_eq!((order.items, order.status.as_str()), (3, "accepted"));
        assert_eq!(order.total.unwrap().amount, 4_510_000);
    }

    #[test]
    fn what_only_the_phone_opens_says_so() {
        // A form under words: the words, and a button that says where.
        let form = sent(said(
            "Your address, please",
            None,
            flow(&[("flow", r#"{"flow_cta":"Fill in"}"#)]),
        ));
        assert_eq!(content::content(&form).unwrap().kind, "text");
        let button = &kept(&form).buttons[0];
        assert_eq!(
            (button.kind.as_str(), button.value.as_str()),
            ("phone", "form")
        );
        // A payment with nothing said: a card of its own, with the sum.
        let pay = sent(said(
            "",
            None,
            flow(&[(
                "review_and_pay",
                r#"{"currency":"TRY","total_amount":{"value":451000,"offset":100}}"#,
            )]),
        ));
        let shown = content::content(&pay).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.text.as_str()),
            ("phone", "💳 Payment request")
        );
        let kept = kept(&pay);
        assert!(kept.buttons.is_empty());
        assert_eq!(kept.phone.unwrap().sum.unwrap().amount, 4_510_000);
        // How an order goes: the words are all there is to it.
        let status = sent(said("On its way", None, flow(&[("order_status", "{}")])));
        assert_eq!(content::content(&status).unwrap().buttons, "");
    }

    #[test]
    fn a_kind_nobody_told_us_of_isnt_dropped_and_a_technical_one_is() {
        let mut message = wa::Message::default();
        message.message_context_info = MessageField::some(wa::MessageContextInfo::default());
        assert!(content::content(&message).is_none());
        let shown = unread(&message).unwrap();
        assert_eq!(
            (shown.kind.as_str(), shown.text.as_str()),
            ("phone", "This message can't be shown here")
        );
        message.sender_key_distribution_message =
            MessageField::some(wa::message::SenderKeyDistributionMessage::default());
        assert!(unread(&message).is_none());
        assert!(unread(&wa::Message::text("hi")).is_none());
    }

    #[test]
    fn an_orders_pictures_come_only_from_whatsapp() {
        assert!(on_whatsapp(
            "https://media-ist1-1.cdn.whatsapp.net/v/t45?x=1"
        ));
        for other in [
            "http://media.cdn.whatsapp.net/a",
            "https://whatsapp.net.example/a",
            "https://a.example/x.whatsapp.net",
            "https://user@a.example#.whatsapp.net",
            "https://a.example:443\\.whatsapp.net/",
            "https://.whatsapp.net/a",
        ] {
            assert!(!on_whatsapp(other), "{other}");
        }
    }

    #[test]
    fn money_that_cant_be_counted_is_no_money() {
        let mut huge = wa::Money::default();
        (huge.value, huge.offset) = (Some(i64::MAX), Some(1));
        assert_eq!(Money::scaled(&huge), None);
        assert_eq!(Money::of(Some(-5), Some("TRY")), None);
        assert_eq!(Money::of(Some(0), Some("TRY")), None);
    }

    #[test]
    fn older_ones_are_read_again_from_what_came() {
        let store = Store::open(std::path::Path::new(":memory:")).unwrap();
        let message = sent(said("Come along", Some(b"lake"), flow(&[])));
        for (id, proto) in [
            ("old", message.encode_to_vec()),
            ("plain", wa::Message::text("hi").encode_to_vec()),
        ] {
            store
                .add_message(&Message {
                    id: id.into(),
                    chat: "905551112233@s.whatsapp.net".into(),
                    ts: 1_700_000_000,
                    text: "Come along".into(),
                    kind: "text".into(),
                    proto,
                    ..Message::default()
                })
                .unwrap();
        }
        content::fill_old_business(&store);
        let read = |id: &str| {
            store
                .messages("905551112233@s.whatsapp.net", 10)
                .unwrap()
                .into_iter()
                .find(|message| message.id == id)
                .unwrap()
        };
        assert_eq!(
            (read("old").kind.as_str(), read("old").caption.as_str()),
            ("image", "Come along")
        );
        assert_eq!(read("plain").kind, "text");
        assert!(
            store
                .media("905551112233@s.whatsapp.net", "old")
                .unwrap()
                .is_some()
        );
    }
}
