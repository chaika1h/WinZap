//! Previews for links we send, as WhatsApp makes them on the sender's
//! device: the page is fetched here, its title, description and picture
//! read from its Open Graph tags (what WhatsApp's own link fetcher reads,
//! and what sites such as X only show to such fetchers), shown above the
//! message box, and sent with the message: the words and a small picture
//! inside it, the full picture uploaded beside it so it shows large.

use super::*;
use std::collections::HashMap;
use std::time::Duration;

/// What WhatsApp's link fetcher calls itself; sites answer it with their
/// preview tags. Facebook's crawler is asked next when a page has none.
const FETCHERS: [&str; 2] = [
    "WhatsApp/2.2412.54 W",
    "facebookexternalhit/1.1 (+http://www.facebook.com/externalhit_uatext.php)",
];

/// No more of a page is read than this (the tags are in its head).
const PAGE_LIMIT: u64 = 1_500_000;

/// Nor of its picture.
const PICTURE_LIMIT: u64 = 8_000_000;

/// A page's preview, as read from it.
#[derive(Debug, Default, Clone, PartialEq)]
pub(super) struct PagePreview {
    pub title: String,
    pub description: String,
    /// The picture's address, made absolute.
    pub image: String,
    /// The page's own address for itself (og:url), when it gives one.
    pub canonical: String,
    /// A video's page (YouTube, a post with a video): its preview says so.
    pub video: bool,
}

/// A preview the interface made ready to send: the words, the small
/// picture that goes inside the message and the full one uploaded.
#[derive(Debug, Default, Clone, Deserialize)]
pub(crate) struct SentPreview {
    pub url: String,
    #[serde(default)]
    pub title: String,
    #[serde(default)]
    pub description: String,
    #[serde(default)]
    pub video: bool,
    /// The small picture (JPEG, base64).
    #[serde(default)]
    pub thumb: String,
    /// The full picture (JPEG, base64) and its size.
    #[serde(default)]
    pub full: String,
    #[serde(default)]
    pub width: u32,
    #[serde(default)]
    pub height: u32,
}

impl Engine {
    /// A link typed in the message box: its page fetched and read, then a
    /// `link_preview` event (with no title when it gave nothing). Nothing
    /// is fetched with link previews turned off.
    pub(super) fn preview_link(&mut self, url: String) {
        if self.store.meta(privacy::LINK_PREVIEWS_OFF).as_deref() == Some("1") {
            return;
        }
        let client = self.connected.then(|| self.client.clone()).flatten();
        let inputs = self.inputs.clone();
        tokio::spawn(async move {
            let found = find(&url, client, true).await;
            let _ = inputs.send(Input::LinkPreview { url, found });
        });
    }

    /// The name and address of a place whose link was pasted to send it, from
    /// that link's preview: a `place_address` event, once there is one. The
    /// page is a site's all the same, so not with previews turned off.
    pub(super) fn find_address(&self, id: u32, url: String, name: String) {
        if self.store.meta(privacy::LINK_PREVIEWS_OFF).as_deref() == Some("1") {
            return;
        }
        let client = self.connected.then(|| self.client.clone()).flatten();
        let emit = self.emit.clone();
        tokio::spawn(async move {
            let Some((page, _)) = find(&url, client, false).await else {
                return;
            };
            if let Some((name, address)) = name_and_address(&page.title, &name) {
                emit.emit(&Event::PlaceAddress { id, name, address });
            }
        });
    }

    pub(super) fn link_previewed(&mut self, url: &str, found: Option<(PagePreview, Vec<u8>)>) {
        use base64::Engine as _;
        let (page, image) = found.unwrap_or_default();
        let site = url_host(if page.canonical.is_empty() {
            url
        } else {
            &page.canonical
        });
        self.emit.emit(&Event::LinkPreview {
            url,
            title: &page.title,
            description: &page.description,
            site: &site,
            canonical: &page.canonical,
            video: page.video,
            image: &base64::engine::general_purpose::STANDARD.encode(image),
        });
    }
}

/// A map's page of a place is called by its name and its address: "Name ·
/// Street 5, City". `known` is its name when the link says that. None when it
/// has no address.
fn name_and_address<'a>(title: &'a str, known: &str) -> Option<(&'a str, &'a str)> {
    const APART: &str = " · ";
    let (name, address) = title
        .strip_prefix(known)
        .filter(|_| !known.is_empty())
        .and_then(|rest| rest.strip_prefix(APART))
        .map(|address| (&title[..known.len()], address))
        .or_else(|| title.split_once(APART))?;
    let (name, address) = (name.trim(), address.trim());
    (!name.is_empty() && !address.is_empty()).then_some((name, address))
}

/// A link's page read, here or else by the phone; with its picture when that
/// is wanted.
async fn find(
    url: &str,
    client: Option<Arc<Client>>,
    pictured: bool,
) -> Option<(PagePreview, Vec<u8>)> {
    let local = url.to_owned();
    let (found, inside) = tokio::task::spawn_blocking(move || {
        let found = fetch(&local, pictured);
        let inside = found.is_none() && leads_inside(&local);
        (found, inside)
    })
    .await
    .unwrap_or((None, true));
    // What isn't fetched here for where it leads isn't the phone's to fetch
    // either: it may be at home in the same network.
    match client {
        Some(client) if found.is_none() && !inside => fetch_via_phone(&client, url).await,
        _ => found,
    }
}

/// The message given its link's preview: the words and small picture in
/// it; the full picture (uploaded by [`upload_full`]) is added after.
pub(super) fn attach_preview(message: &mut wa::Message, preview: &SentPreview) {
    use base64::Engine as _;
    use wa::message::extended_text_message::PreviewType;
    use whatsapp_rust::waproto::protobuf::MessageField;
    // A plain text becomes an extended one, which carries previews.
    if let Some(text) = message.conversation.take() {
        let mut extended = wa::message::ExtendedTextMessage::default();
        extended.text = Some(text);
        message.extended_text_message = MessageField::some(extended);
    }
    let Some(extended) = message.extended_text_message.as_option_mut() else {
        return;
    };
    extended.matched_text = Some(preview.url.clone());
    extended.title = Some(preview.title.clone());
    if !preview.description.is_empty() {
        extended.description = Some(preview.description.clone());
    }
    extended.preview_type = Some(if preview.video {
        PreviewType::VIDEO
    } else {
        PreviewType::NONE
    });
    if let Ok(thumb) = base64::engine::general_purpose::STANDARD.decode(&preview.thumb)
        && !thumb.is_empty()
    {
        extended.jpeg_thumbnail = Some(thumb);
    }
    if preview.width > 0 && preview.height > 0 {
        extended.thumbnail_width = Some(preview.width);
        extended.thumbnail_height = Some(preview.height);
    }
}

/// The full picture uploaded, and where it is put in the message, so it
/// shows large as WhatsApp's do. Without it the small one still shows.
pub(super) async fn upload_full(client: &Client, message: &mut wa::Message, full: &str) {
    use base64::Engine as _;
    use whatsapp_rust::download::MediaType;
    use whatsapp_rust::upload::UploadOptions;
    let Ok(bytes) = base64::engine::general_purpose::STANDARD.decode(full) else {
        return;
    };
    if bytes.is_empty() {
        return;
    }
    match client
        .upload(bytes, MediaType::LinkThumbnail, UploadOptions::new())
        .await
    {
        Ok(uploaded) => {
            if let Some(extended) = message.extended_text_message.as_option_mut() {
                extended.thumbnail_direct_path = Some(uploaded.direct_path);
                extended.thumbnail_sha256 = Some(uploaded.file_sha256.to_vec());
                extended.thumbnail_enc_sha256 = Some(uploaded.file_enc_sha256.to_vec());
                extended.media_key = Some(uploaded.media_key.to_vec());
                extended.media_key_timestamp = Some(uploaded.media_key_timestamp);
            }
        }
        Err(error) => log::info!("link's full picture not uploaded: {error}"),
    }
}

/// The page's preview and its picture's bytes (none when it has no
/// picture, it couldn't be fetched or isn't wanted); `None` when the page gave
/// nothing.
fn fetch(url: &str, pictured: bool) -> Option<(PagePreview, Vec<u8>)> {
    let address = if url.contains("://") {
        url.to_owned()
    } else {
        format!("https://{url}")
    };
    if !is_public_url(&address) {
        return None;
    }
    let mut page = None;
    for fetcher in FETCHERS {
        let Some((html, at)) = get_text(&address, fetcher) else {
            continue;
        };
        let read = read_page(&at, &html);
        if !read.title.is_empty() {
            page = Some(read);
            break;
        }
    }
    let page = page?;
    let image = if !pictured || page.image.is_empty() || !is_public_url(&page.image) {
        Vec::new()
    } else {
        get_bytes(&page.image, FETCHERS[0]).unwrap_or_default()
    };
    Some((page, image))
}

/// Falls back to the primary phone's native link-preview generator (WhatsApp PDO)
/// when a site blocks direct desktop fetches (e.g. anti-bot or login walls).
async fn fetch_via_phone(client: &Arc<Client>, url: &str) -> Option<(PagePreview, Vec<u8>)> {
    let address = if url.contains("://") {
        url.to_owned()
    } else {
        format!("https://{url}")
    };
    if !is_public_url(&address) {
        return None;
    }
    let preview = client
        .generate_link_preview(&address, whatsapp_rust::LinkPreviewOptions::default())
        .await
        .ok()?;
    let title = preview
        .title
        .as_deref()
        .map(str::trim)
        .filter(|title| !title.is_empty())?;
    let description = preview
        .description
        .as_deref()
        .map(str::trim)
        .unwrap_or_default();
    let canonical = if preview.url.is_empty() {
        String::new()
    } else {
        preview.url
    };
    let page = PagePreview {
        title: clip(title, 300),
        description: clip(description, 500),
        image: String::new(),
        canonical,
        video: preview.preview_type == whatsapp_rust::LinkPreviewType::Video,
    };
    let image = preview.jpeg_thumbnail.unwrap_or_default();
    Some((page, image))
}

fn agent() -> ureq::Agent {
    // Redirects are followed manually below so every hop is checked.
    public_agent(
        ureq::Agent::config_builder()
            .timeout_global(Some(Duration::from_secs(10)))
            .max_redirects(0)
            .http_status_as_error(false)
            .build(),
    )
}

/// Only public http/https addresses: never local files, localhost, or
/// private/link-local addresses on the user's network.
fn is_public_url(url: &str) -> bool {
    let Some((scheme, rest)) = url.split_once("://") else {
        return false;
    };
    if !scheme.eq_ignore_ascii_case("http") && !scheme.eq_ignore_ascii_case("https") {
        return false;
    }
    let authority = rest.split(['/', '?', '#']).next().unwrap_or("");
    let host_port = authority.rsplit('@').next().unwrap_or("");
    if host_port.is_empty() {
        return false;
    }
    let host = if let Some(bracketed) = host_port.strip_prefix('[') {
        let Some((addr, _)) = bracketed.split_once(']') else {
            return false;
        };
        addr
    } else {
        host_port.split(':').next().unwrap_or("")
    };
    let lower = host.trim_end_matches('.').to_ascii_lowercase();
    if lower.is_empty()
        || lower == "localhost"
        || lower.ends_with(".localhost")
        || lower.ends_with(".local")
        || lower.ends_with(".internal")
    {
        return false;
    }
    if let Ok(ip) = lower.parse::<std::net::IpAddr>() {
        return is_public_ip(ip);
    }
    true
}

fn is_public_ip(ip: std::net::IpAddr) -> bool {
    match ip {
        std::net::IpAddr::V4(v4) => {
            let [a, b, c, _] = v4.octets();
            !v4.is_loopback()
                && !v4.is_private()
                && !v4.is_link_local()
                && !v4.is_documentation()
                && !v4.is_multicast()
                // Carriers' own, tests' own, and what is reserved (the
                // broadcast address with it).
                && !(a == 100 && (64..=127).contains(&b))
                && !(a == 192 && b == 0 && c == 0)
                && !(a == 198 && (18..=19).contains(&b))
                && a < 240
                && a != 0
        }
        std::net::IpAddr::V6(v6) => {
            // An IPv4 address in it is where it leads, however it is put
            // there: as it is, by NAT64 or by 6to4.
            let [s0, s1, s2, _, _, _, s6, s7] = v6.segments();
            let inner = |high: u16, low: u16| {
                let ([a, b], [c, d]) = (high.to_be_bytes(), low.to_be_bytes());
                is_public_ip(std::net::Ipv4Addr::new(a, b, c, d).into())
            };
            if v6.to_ipv4_mapped().is_some() || (s0, s1) == (0x64, 0xff9b) {
                return inner(s6, s7);
            }
            if s0 == 0x2002 {
                return inner(s1, s2);
            }
            !v6.is_loopback()
                && !v6.is_unspecified()
                && !v6.is_multicast()
                && (s0 & 0xfe00) != 0xfc00
                // Link-local, and the site-local that came before fc00::/7.
                && (s0 & 0xff80) != 0xfe80
                // Teredo's tunnels, documentation, discard.
                && !(s0 == 0x2001 && (s1 == 0 || s1 == 0xdb8))
                && s0 != 0x100
                && s0 != 0
        }
    }
}

/// Where a URL's host leads. `None` when that can't be told.
fn addresses(url: &str) -> Option<Vec<std::net::IpAddr>> {
    let (scheme, rest) = url.split_once("://")?;
    let authority = rest.split(['/', '?', '#']).next().unwrap_or("");
    let host_port = authority.rsplit('@').next().unwrap_or("");
    let default_port: u16 = if scheme.eq_ignore_ascii_case("http") {
        80
    } else {
        443
    };
    let has_port = if host_port.starts_with('[') {
        host_port.contains("]:")
    } else {
        host_port.contains(':')
    };
    let lookup = if has_port {
        host_port.to_owned()
    } else {
        format!("{host_port}:{default_port}")
    };
    use std::net::ToSocketAddrs as _;
    let found: Vec<_> = lookup.to_socket_addrs().ok()?.map(|at| at.ip()).collect();
    (!found.is_empty()).then_some(found)
}

/// Whether the URL's host leads only to public addresses.
pub(super) fn resolves_public(url: &str) -> bool {
    is_public_url(url) && addresses(url).is_some_and(|all| all.into_iter().all(is_public_ip))
}

/// Whether a link typed leads into this network or this PC. One whose host
/// can't be looked up here doesn't, for all that is known.
fn leads_inside(url: &str) -> bool {
    let address = if url.contains("://") {
        url.to_owned()
    } else {
        format!("https://{url}")
    };
    !is_public_url(&address)
        || addresses(&address).is_some_and(|all| !all.into_iter().all(is_public_ip))
}

/// Looks hosts up for what is fetched from the open internet, and gives only
/// public addresses. What is connected to is then what was checked: looked up
/// once to check and again to connect, a name could lead elsewhere by then.
#[derive(Debug, Default)]
pub(super) struct PublicResolver(ureq::unversioned::resolver::DefaultResolver);

impl ureq::unversioned::resolver::Resolver for PublicResolver {
    fn resolve(
        &self,
        uri: &ureq::http::Uri,
        config: &ureq::config::Config,
        timeout: ureq::unversioned::transport::NextTimeout,
    ) -> Result<ureq::unversioned::resolver::ResolvedSocketAddrs, ureq::Error> {
        let found = self.0.resolve(uri, config, timeout)?;
        // The user's own proxy may be on this PC; it does the looking up then.
        if config.proxy().is_some() {
            return Ok(found);
        }
        let mut public = self.empty();
        for at in found.iter().filter(|at| is_public_ip(at.ip())) {
            public.push(*at);
        }
        if public.is_empty() {
            return Err(ureq::Error::HostNotFound);
        }
        Ok(public)
    }
}

/// An agent that connects only to public addresses.
pub(super) fn public_agent(config: ureq::config::Config) -> ureq::Agent {
    ureq::Agent::with_parts(
        config,
        ureq::unversioned::transport::DefaultConnector::default(),
        PublicResolver::default(),
    )
}

/// Follows up to 8 redirects, checking each destination before connecting.
fn get_response(
    url: &str,
    fetcher: &str,
    accept: Option<&str>,
) -> Option<(ureq::http::Response<ureq::Body>, String)> {
    let client = agent();
    let mut current = url.to_owned();
    for _ in 0..=8 {
        if !resolves_public(&current) {
            return None;
        }
        let mut req = client.get(&current).header("User-Agent", fetcher);
        if let Some(accept) = accept {
            req = req
                .header("Accept", accept)
                .header("Accept-Language", "en-US,en;q=0.9");
        }
        let response = req.call().ok()?;
        let status = response.status().as_u16();
        if matches!(status, 301 | 302 | 303 | 307 | 308) {
            let location = response.headers().get("location")?.to_str().ok()?;
            current = absolute(&current, location);
            continue;
        }
        if (200..300).contains(&status) {
            return Some((response, current));
        }
        return None;
    }
    None
}

/// A page's text and where it ended up (after redirects). Reads up to
/// `PAGE_LIMIT` bytes (the Open Graph tags live in `<head>`), truncating
/// larger pages cleanly instead of rejecting them.
fn get_text(url: &str, fetcher: &str) -> Option<(String, String)> {
    use std::io::Read as _;
    let (mut response, at) = get_response(url, fetcher, Some("text/html,application/xhtml+xml"))?;
    let mut bytes = Vec::new();
    response
        .body_mut()
        .as_reader()
        .take(PAGE_LIMIT)
        .read_to_end(&mut bytes)
        .ok()?;
    Some((String::from_utf8_lossy(&bytes).into_owned(), at))
}

fn get_bytes(url: &str, fetcher: &str) -> Option<Vec<u8>> {
    let (mut response, _) = get_response(url, fetcher, None)?;
    response
        .body_mut()
        .with_config()
        .limit(PICTURE_LIMIT)
        .read_to_vec()
        .ok()
}

/// A page's title, description, picture and own address, from its Open
/// Graph (or Twitter) tags, else its `<title>` and description.
pub(super) fn read_page(page_url: &str, html: &str) -> PagePreview {
    // Only the head matters; a page's body can be huge.
    let head = match find_ignoring_case(html, "</head") {
        Some(end) => &html[..end],
        None => html,
    };
    let mut tags: HashMap<String, String> = HashMap::new();
    for attributes in meta_tags(head) {
        let key = attributes
            .get("property")
            .or_else(|| attributes.get("name"))
            .or_else(|| attributes.get("itemprop"))
            .map(|key| key.to_ascii_lowercase());
        if let (Some(key), Some(content)) = (key, attributes.get("content")) {
            // The first of each counts, as WhatsApp's fetcher reads them.
            tags.entry(key)
                .or_insert_with(|| unescape(content).trim().to_owned());
        }
    }
    let first = |keys: &[&str]| {
        keys.iter()
            .filter_map(|key| tags.get(*key))
            .find(|value| !value.is_empty())
            .cloned()
            .unwrap_or_default()
    };
    let mut title = first(&["og:title", "twitter:title"]);
    if title.is_empty() {
        title = title_tag(head);
    }
    let description = first(&["og:description", "twitter:description", "description"]);
    let image = first(&[
        "og:image:secure_url",
        "og:image",
        "og:image:url",
        "twitter:image",
        "twitter:image:src",
        "image",
    ]);
    let kind = first(&["og:type"]);
    PagePreview {
        title: clip(&title, 300),
        description: clip(&description, 500),
        image: if image.is_empty() {
            String::new()
        } else {
            absolute(page_url, &image)
        },
        canonical: first(&["og:url"]),
        video: kind.starts_with("video")
            || !first(&["og:video", "og:video:url", "og:video:secure_url"]).is_empty(),
    }
}

/// Each `<meta ...>` tag's attributes.
fn meta_tags(html: &str) -> Vec<HashMap<String, String>> {
    let lower = html.to_ascii_lowercase();
    let mut found = Vec::new();
    let mut from = 0;
    while let Some(at) = lower[from..].find("<meta") {
        let start = from + at + 5;
        let Some(length) = lower[start..].find('>') else {
            break;
        };
        found.push(attributes(&html[start..start + length]));
        from = start + length;
    }
    found
}

/// A tag's `name="value"` pairs (quoted either way, or not at all).
fn attributes(tag: &str) -> HashMap<String, String> {
    let mut found = HashMap::new();
    let chars: Vec<char> = tag.chars().collect();
    let mut index = 0;
    while index < chars.len() {
        while index < chars.len() && (chars[index].is_whitespace() || chars[index] == '/') {
            index += 1;
        }
        let name_start = index;
        while index < chars.len()
            && !chars[index].is_whitespace()
            && chars[index] != '='
            && chars[index] != '/'
        {
            index += 1;
        }
        let name: String = chars[name_start..index]
            .iter()
            .collect::<String>()
            .to_ascii_lowercase();
        while index < chars.len() && chars[index].is_whitespace() {
            index += 1;
        }
        if index < chars.len() && chars[index] == '=' {
            index += 1;
            while index < chars.len() && chars[index].is_whitespace() {
                index += 1;
            }
            let value = if index < chars.len() && (chars[index] == '"' || chars[index] == '\'') {
                let quote = chars[index];
                index += 1;
                let value_start = index;
                while index < chars.len() && chars[index] != quote {
                    index += 1;
                }
                let value: String = chars[value_start..index].iter().collect();
                index += 1;
                value
            } else {
                let value_start = index;
                while index < chars.len() && !chars[index].is_whitespace() {
                    index += 1;
                }
                chars[value_start..index].iter().collect()
            };
            if !name.is_empty() {
                found.entry(name).or_insert(value);
            }
        } else if name.is_empty() {
            index += 1;
        }
    }
    found
}

fn title_tag(head: &str) -> String {
    let Some(open) = find_ignoring_case(head, "<title") else {
        return String::new();
    };
    let Some(close) = head[open..].find('>') else {
        return String::new();
    };
    let start = open + close + 1;
    let end = find_ignoring_case(&head[start..], "</title").map_or(head.len(), |end| start + end);
    unescape(head[start..end].trim())
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
}

fn find_ignoring_case(text: &str, needle: &str) -> Option<usize> {
    text.to_ascii_lowercase().find(needle)
}

/// HTML's character references in a tag's value: `&amp;`, `&#39;`, `&#x27;`…
fn unescape(text: &str) -> String {
    if !text.contains('&') {
        return text.to_owned();
    }
    let mut out = String::with_capacity(text.len());
    let mut rest = text;
    while let Some(at) = rest.find('&') {
        out.push_str(&rest[..at]);
        rest = &rest[at..];
        // Looked for among bytes: 12 of them may end inside a letter ("ö").
        let near = &rest.as_bytes()[..rest.len().min(12)];
        let Some(end) = near.iter().position(|byte| *byte == b';') else {
            out.push('&');
            rest = &rest[1..];
            continue;
        };
        let entity = &rest[1..end];
        let decoded = match entity {
            "amp" => Some('&'),
            "lt" => Some('<'),
            "gt" => Some('>'),
            "quot" => Some('"'),
            "apos" => Some('\''),
            "nbsp" => Some(' '),
            _ => entity
                .strip_prefix("#x")
                .or_else(|| entity.strip_prefix("#X"))
                .and_then(|hex| u32::from_str_radix(hex, 16).ok())
                .or_else(|| entity.strip_prefix('#').and_then(|dec| dec.parse().ok()))
                .and_then(char::from_u32),
        };
        match decoded {
            Some(character) => {
                out.push(character);
                rest = &rest[end + 1..];
            }
            None => {
                out.push('&');
                rest = &rest[1..];
            }
        }
    }
    out.push_str(rest);
    out
}

/// An address on the page made absolute: "//cdn…", "/img…", "img…".
pub(super) fn absolute(page_url: &str, href: &str) -> String {
    if href.contains("://") {
        return href.to_owned();
    }
    let scheme = page_url.split("://").next().unwrap_or("https");
    if let Some(rest) = href.strip_prefix("//") {
        return format!("{scheme}://{rest}");
    }
    let after_scheme = page_url
        .split_once("://")
        .map_or(page_url, |(_, rest)| rest);
    let host = after_scheme.split(['/', '?', '#']).next().unwrap_or("");
    if href.starts_with('/') {
        return format!("{scheme}://{host}{href}");
    }
    let path = after_scheme.split(['?', '#']).next().unwrap_or("");
    let folder = path.rfind('/').map_or(host, |slash| &path[..slash]);
    format!("{scheme}://{folder}/{href}")
}

/// The address's host, without "www." ("x.com").
fn url_host(url: &str) -> String {
    let after = url.split_once("://").map_or(url, |(_, rest)| rest);
    let host = after.split(['/', '?', '#', ':']).next().unwrap_or("");
    host.strip_prefix("www.")
        .unwrap_or(host)
        .to_ascii_lowercase()
}

fn clip(text: &str, chars: usize) -> String {
    if text.chars().count() <= chars {
        return text.to_owned();
    }
    let mut clipped: String = text.chars().take(chars).collect();
    clipped.push('…');
    clipped
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_pages_open_graph_tags_make_its_preview() {
        let html = r#"<html><head>
            <title>Ignored when og:title is there</title>
            <meta property="og:title" content="example (@example) on X" />
            <meta property='og:description' content='yar&#305;n sabah kahve &amp; simit'>
            <meta property="og:image" content="//pbs.twimg.com/media/a.jpg">
            <meta property="og:type" content="video.other">
            <meta property="og:url" content="https://x.com/example/status/1">
            </head><body><meta property="og:title" content="not this"></body></html>"#;
        let page = read_page("https://x.com/example/status/1?s=20", html);
        assert_eq!(page.title, "example (@example) on X");
        assert_eq!(page.description, "yarın sabah kahve & simit");
        assert_eq!(page.image, "https://pbs.twimg.com/media/a.jpg");
        assert_eq!(page.canonical, "https://x.com/example/status/1");
        assert!(page.video);
    }

    #[test]
    fn a_places_page_says_its_address() {
        let says = name_and_address;
        for (title, known, name, address) in [
            (
                "Köşe Fırın · Mevlana, Gül Cd. No:5, 34000 Örnekköy/İstanbul",
                "Köşe Fırın",
                "Köşe Fırın",
                "Mevlana, Gül Cd. No:5, 34000 Örnekköy/İstanbul",
            ),
            ("Köşe Fırın · Gül Cd. 5", "", "Köşe Fırın", "Gül Cd. 5"),
            ("Köşe Fırın · Gül Cd. 5", "Kose", "Köşe Fırın", "Gül Cd. 5"),
            // A name with the same dot in it.
            (
                "Ali · Usta · Gül Cd. 5",
                "Ali · Usta",
                "Ali · Usta",
                "Gül Cd. 5",
            ),
        ] {
            assert_eq!(says(title, known), Some((name, address)));
        }
        for title in [
            "Google Maps",
            "",
            "Köşe Fırın",
            "Köşe Fırın · ",
            " · Gül Cd. 5",
        ] {
            assert_eq!(says(title, "Köşe Fırın"), None, "{title}");
        }
    }

    #[test]
    fn a_page_without_tags_gives_its_title_and_relative_pictures_are_made_absolute() {
        let html = "<head><TITLE>\n  A  page \n</TITLE><meta name=description content=Plain><meta name=\"twitter:image\" content=\"img/b.png\"></head>";
        let page = read_page("https://example.com/news/item.html", html);
        assert_eq!(page.title, "A page");
        assert_eq!(page.description, "Plain");
        assert_eq!(page.image, "https://example.com/news/img/b.png");
        assert!(!page.video);
        assert_eq!(
            absolute("https://a.com/x/y", "/z.jpg"),
            "https://a.com/z.jpg"
        );
        assert_eq!(url_host("https://www.YouTube.com/watch?v=1"), "youtube.com");
    }

    #[test]
    fn a_lone_ampersand_before_turkish_letters_is_kept() {
        // 12 bytes from the "&" end inside the "ö".
        assert_eq!(
            unescape("Kılıf & Telefon Gövdesi"),
            "Kılıf & Telefon Gövdesi"
        );
        for ahead in 0..14 {
            let text = format!("A &{}öğüş &amp; ğ&#305;", "x".repeat(ahead));
            let read = format!("A &{}öğüş & ğı", "x".repeat(ahead));
            assert_eq!(unescape(&text), read);
        }
    }

    #[test]
    fn a_preview_turns_a_plain_text_into_one_that_carries_it() {
        let mut message = wa::Message::text("look https://x.com/a".to_owned());
        attach_preview(
            &mut message,
            &SentPreview {
                url: "https://x.com/a".into(),
                title: "Title".into(),
                thumb: "AQID".into(),
                width: 600,
                height: 315,
                ..SentPreview::default()
            },
        );
        assert!(message.conversation.is_none());
        let extended = message.extended_text_message.as_option().unwrap();
        assert_eq!(extended.text.as_deref(), Some("look https://x.com/a"));
        assert_eq!(extended.matched_text.as_deref(), Some("https://x.com/a"));
        assert_eq!(extended.title.as_deref(), Some("Title"));
        assert_eq!(extended.jpeg_thumbnail.as_deref(), Some(&[1u8, 2, 3][..]));
        assert_eq!(
            (extended.thumbnail_width, extended.thumbnail_height),
            (Some(600), Some(315))
        );
    }

    /// However it is written: a name that leads home, a number that is an address.
    #[test]
    fn a_link_that_leads_inside_is_told() {
        assert!(leads_inside("localhost:8080/admin"));
        assert!(leads_inside("http://192.168.1.1/"));
        // Windows takes that for a name, and finds none.
        use std::net::ToSocketAddrs as _;
        assert_eq!(
            leads_inside("http://2130706433/"),
            ("2130706433", 80).to_socket_addrs().is_ok()
        );
        // One that isn't found: for all that is known, it doesn't.
        assert!(!leads_inside("https://nobody.invalid/"));
    }

    /// What was looked up is what is connected to.
    #[test]
    fn nothing_is_connected_to_inside() {
        let agent = public_agent(ureq::Agent::config_builder().proxy(None).build());
        for inside in ["http://localhost:9/", "http://127.0.0.1:9/"] {
            let answer = agent.get(inside).call();
            assert!(
                matches!(answer, Err(ureq::Error::HostNotFound)),
                "{answer:?}"
            );
        }
        // Refused as those are, or no name at all, as Windows has it.
        assert!(agent.get("http://2130706433:9/").call().is_err());
    }

    #[test]
    fn non_public_preview_urls_are_rejected() {
        assert!(is_public_url("https://example.com/page"));
        assert!(is_public_url("http://93.184.216.34/pic.jpg"));
        assert!(!is_public_url("file:///C:/Windows/win.ini"));
        assert!(!is_public_url("ftp://example.com/a"));
        assert!(!is_public_url("http://localhost:8080/secret"));
        assert!(!is_public_url("http://127.0.0.1/admin"));
        assert!(!is_public_url("http://192.168.1.1/"));
        assert!(!is_public_url("http://10.0.0.1/"));
        assert!(!is_public_url("http://169.254.169.254/latest/meta-data/"));
        assert!(!is_public_url("http://[::1]/"));
        assert!(!is_public_url("http://[::ffff:127.0.0.1]/"));
        // The same address by other ways, and ones that lead nowhere public.
        for inside in [
            "64:ff9b::7f00:1",
            "64:ff9b::c0a8:101",
            "2002:c0a8:101::1",
            "2001::1",
            "fec0::1",
            "fe80::1",
            "::7f00:1",
        ] {
            assert!(!is_public_url(&format!("http://[{inside}]/")), "{inside}");
        }
        for inside in ["198.18.0.1", "192.0.0.8", "240.0.0.1", "255.255.255.255"] {
            assert!(!is_public_url(&format!("http://{inside}/")), "{inside}");
        }
        assert!(is_public_url("http://[2606:4700::1111]/"));
        assert!(is_public_url("http://[64:ff9b::808:808]/"));
        assert!(is_public_url("http://198.20.0.1/"));
        assert!(!is_public_url("http://router.local/"));
    }
}
