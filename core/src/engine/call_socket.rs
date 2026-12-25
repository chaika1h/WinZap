//! The socket a call's sound and picture come through. The library opens one
//! itself, with the room Windows gives it: 64 KB, less than a video call's
//! largest frame. One that comes in a rush (the frames that stand alone, sent
//! after each loss) could overflow it before it is read, and what doesn't fit
//! is thrown away: a loss that brings the next.

use std::net::SocketAddr;

use async_trait::async_trait;
use tokio::net::UdpSocket;
use whatsapp_rust::voip::transport::{BoxedDatagram, DatagramDialer};
use whatsapp_rust::voip::{RelayResult, RelayTransportError};

/// About two seconds of a call's picture.
const ROOM: usize = 1 << 20;

/// Opens a call's sockets with [`ROOM`] for what comes.
pub(super) struct Roomy;

#[async_trait]
impl DatagramDialer for Roomy {
    async fn dial(&self, relay: SocketAddr) -> RelayResult<BoxedDatagram> {
        let any = if relay.is_ipv6() {
            "[::]:0"
        } else {
            "0.0.0.0:0"
        };
        let socket = UdpSocket::bind(any)
            .await
            .map_err(RelayTransportError::adapter)?;
        // Without it the call goes on as it would have.
        if let Err(error) = socket2::SockRef::from(&socket).set_recv_buffer_size(ROOM) {
            log::warn!("call: no more room for what comes: {error}");
        }
        socket
            .connect(relay)
            .await
            .map_err(RelayTransportError::adapter)?;
        Ok(Box::new(socket))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn a_calls_socket_talks_to_its_relay() {
        let relay = UdpSocket::bind("127.0.0.1:0").await.unwrap();
        let ours = Roomy.dial(relay.local_addr().unwrap()).await.unwrap();
        std::future::poll_fn(|cx| ours.poll_send(cx, b"hello"))
            .await
            .unwrap();
        let mut got = [0; 16];
        let (length, from) = relay.recv_from(&mut got).await.unwrap();
        assert_eq!(&got[..length], b"hello");
        relay.send_to(b"back", from).await.unwrap();
        let mut buffer = tokio::io::ReadBuf::new(&mut got);
        std::future::poll_fn(|cx| ours.poll_recv(cx, &mut buffer))
            .await
            .unwrap();
        assert_eq!(buffer.filled(), b"back");
    }
}
