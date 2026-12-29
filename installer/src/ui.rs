#![cfg(windows)]

use std::path::PathBuf;
use std::sync::{Arc, Mutex};

use windows::Win32::Foundation::{COLORREF, HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
use windows::Win32::Graphics::Direct2D::Common::{
    D2D_RECT_F, D2D_SIZE_U, D2D1_ALPHA_MODE_PREMULTIPLIED, D2D1_COLOR_F, D2D1_PIXEL_FORMAT,
};
use windows::Win32::Graphics::Direct2D::{
    D2D1_BITMAP_INTERPOLATION_MODE_LINEAR, D2D1_ELLIPSE, D2D1_FACTORY_TYPE_SINGLE_THREADED,
    D2D1_HWND_RENDER_TARGET_PROPERTIES, D2D1_PRESENT_OPTIONS_NONE, D2D1_RENDER_TARGET_PROPERTIES,
    D2D1_RENDER_TARGET_TYPE_DEFAULT, D2D1_ROUNDED_RECT, D2D1CreateFactory, ID2D1Bitmap,
    ID2D1Factory, ID2D1HwndRenderTarget, ID2D1SolidColorBrush,
};
use windows::Win32::Graphics::DirectWrite::{
    DWRITE_FACTORY_TYPE_SHARED, DWRITE_FONT_STRETCH_NORMAL, DWRITE_FONT_STYLE_NORMAL,
    DWRITE_FONT_WEIGHT_NORMAL, DWRITE_FONT_WEIGHT_SEMI_BOLD, DWRITE_PARAGRAPH_ALIGNMENT_CENTER,
    DWRITE_TEXT_ALIGNMENT_CENTER, DWRITE_TEXT_ALIGNMENT_LEADING, DWRITE_TEXT_ALIGNMENT_TRAILING,
    DWRITE_TRIMMING, DWRITE_TRIMMING_GRANULARITY_CHARACTER, DWRITE_WORD_WRAPPING_NO_WRAP,
    DWRITE_WORD_WRAPPING_WRAP, DWriteCreateFactory, IDWriteFactory, IDWriteTextFormat,
};
use windows::Win32::Graphics::Dwm::{
    DWMSBT_MAINWINDOW, DWMWA_SYSTEMBACKDROP_TYPE, DWMWA_USE_IMMERSIVE_DARK_MODE,
    DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND, DwmExtendFrameIntoClientArea,
    DwmSetWindowAttribute,
};
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_B8G8R8A8_UNORM;
use windows::Win32::Graphics::Gdi::{BeginPaint, EndPaint, InvalidateRect, PAINTSTRUCT};
use windows::Win32::Graphics::Imaging::{
    CLSID_WICImagingFactory, GUID_WICPixelFormat32bppPBGRA, IWICImagingFactory,
    WICBitmapDitherTypeNone, WICBitmapPaletteTypeCustom, WICDecodeMetadataCacheOnLoad,
};
use windows::Win32::System::Com::{
    CLSCTX_INPROC_SERVER, COINIT_APARTMENTTHREADED, CoCreateInstance, CoInitializeEx,
    CoUninitialize,
};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::UI::Controls::MARGINS;
use windows::Win32::UI::HiDpi::{AdjustWindowRectExForDpi, GetDpiForWindow};
use windows::Win32::UI::Input::KeyboardAndMouse::{
    ReleaseCapture, SetCapture, TME_LEAVE, TRACKMOUSEEVENT, TrackMouseEvent, VK_ESCAPE, VK_RETURN,
};
const WM_MOUSELEAVE: u32 = 0x02A3;
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GWLP_USERDATA, GetClientRect,
    GetMessageW, GetSystemMetrics, GetWindowLongPtrW, IDC_ARROW, IDC_HAND, LoadCursorW, LoadIconW,
    MSG, PostMessageW, PostQuitMessage, RegisterClassExW, SM_CXSCREEN, SM_CYSCREEN, SW_SHOW,
    SWP_NOACTIVATE, SWP_NOMOVE, SWP_NOZORDER, SetCursor, SetWindowLongPtrW, SetWindowPos,
    ShowWindow, TranslateMessage, WM_APP, WM_CLOSE, WM_CREATE, WM_DESTROY, WM_DPICHANGED,
    WM_ERASEBKGND, WM_KEYDOWN, WM_LBUTTONDOWN, WM_LBUTTONUP, WM_MOUSEMOVE, WM_NCCREATE, WM_PAINT,
    WM_SETCURSOR, WM_SETTINGCHANGE, WM_SIZE, WNDCLASSEXW, WS_CAPTION, WS_CLIPCHILDREN,
    WS_MINIMIZEBOX, WS_SYSMENU,
};
use windows::core::{PCWSTR, w};
use windows_numerics::Vector2;

fn pt(x: f32, y: f32) -> Vector2 {
    Vector2 { X: x, Y: y }
}

use crate::i18n::Strings;
use crate::install::{
    self, ExistingInstall, InstallOptions, ProgressEvent, default_install_dir, is_system_dark_mode,
};
use crate::payload::PayloadInfo;

const LOGO_PNG: &[u8] = include_bytes!("../../app/Assets/WinZap-256.png");
const WM_PROGRESS: u32 = WM_APP + 10;

const WIN_WIDTH_DIP: f32 = 468.0;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Mode {
    Install,
    Update,
    Uninstall,
}

#[derive(Debug, Clone, PartialEq)]
enum Stage {
    Ready,
    Working { status: String, progress: f32 },
    Done,
    Error(String),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum ControlId {
    ToggleDesktop,
    ToggleStartup,
    ExpandFolder,
    BrowseFolder,
    ToggleKeepData,
    PrimaryBtn,
    SecondaryBtn,
}

#[derive(Clone, Copy)]
struct HitBox {
    id: ControlId,
    rect: D2D_RECT_F,
}

#[derive(Clone, Copy)]
struct Palette {
    fallback_bg: D2D1_COLOR_F,
    card_bg: D2D1_COLOR_F,
    card_border: D2D1_COLOR_F,
    divider: D2D1_COLOR_F,
    text_primary: D2D1_COLOR_F,
    text_secondary: D2D1_COLOR_F,
    accent: D2D1_COLOR_F,
    accent_hover: D2D1_COLOR_F,
    accent_pressed: D2D1_COLOR_F,
    accent_text: D2D1_COLOR_F,
    pill_bg: D2D1_COLOR_F,
    pill_text: D2D1_COLOR_F,
    danger: D2D1_COLOR_F,
    danger_hover: D2D1_COLOR_F,
    danger_pressed: D2D1_COLOR_F,
    sec_bg: D2D1_COLOR_F,
    sec_hover: D2D1_COLOR_F,
    sec_pressed: D2D1_COLOR_F,
    sec_border: D2D1_COLOR_F,
    toggle_off_border: D2D1_COLOR_F,
    toggle_off_thumb: D2D1_COLOR_F,
    toggle_on_thumb: D2D1_COLOR_F,
    row_hover: D2D1_COLOR_F,
    progress_track: D2D1_COLOR_F,
    progress_fill: D2D1_COLOR_F,
    error_bg: D2D1_COLOR_F,
    error_text: D2D1_COLOR_F,
}

fn rgba(r: u8, g: u8, b: u8, a: f32) -> D2D1_COLOR_F {
    D2D1_COLOR_F {
        r: r as f32 / 255.0,
        g: g as f32 / 255.0,
        b: b as f32 / 255.0,
        a,
    }
}

fn palette(dark: bool) -> Palette {
    if dark {
        Palette {
            fallback_bg: rgba(0x20, 0x20, 0x20, 1.0),
            card_bg: rgba(0xFF, 0xFF, 0xFF, 0.055),
            card_border: rgba(0xFF, 0xFF, 0xFF, 0.09),
            divider: rgba(0xFF, 0xFF, 0xFF, 0.07),
            text_primary: rgba(0xFF, 0xFF, 0xFF, 0.96),
            text_secondary: rgba(0xC6, 0xC6, 0xC6, 0.85),
            accent: rgba(0x00, 0xA8, 0x84, 1.0),
            accent_hover: rgba(0x00, 0xBE, 0x96, 1.0),
            accent_pressed: rgba(0x00, 0x8E, 0x70, 1.0),
            accent_text: rgba(0xFF, 0xFF, 0xFF, 1.0),
            pill_bg: rgba(0x00, 0xA8, 0x84, 0.20),
            pill_text: rgba(0x45, 0xE1, 0xB8, 1.0),
            danger: rgba(0xC4, 0x2B, 0x1C, 1.0),
            danger_hover: rgba(0xD9, 0x3B, 0x2B, 1.0),
            danger_pressed: rgba(0xA6, 0x22, 0x15, 1.0),
            sec_bg: rgba(0xFF, 0xFF, 0xFF, 0.06),
            sec_hover: rgba(0xFF, 0xFF, 0xFF, 0.10),
            sec_pressed: rgba(0xFF, 0xFF, 0xFF, 0.04),
            sec_border: rgba(0xFF, 0xFF, 0xFF, 0.11),
            toggle_off_border: rgba(0xA0, 0xA0, 0xA0, 0.85),
            toggle_off_thumb: rgba(0xD4, 0xD4, 0xD4, 0.95),
            toggle_on_thumb: rgba(0xFF, 0xFF, 0xFF, 1.0),
            row_hover: rgba(0xFF, 0xFF, 0xFF, 0.045),
            progress_track: rgba(0xFF, 0xFF, 0xFF, 0.12),
            progress_fill: rgba(0x25, 0xD3, 0x66, 1.0),
            error_bg: rgba(0xC4, 0x2B, 0x1C, 0.20),
            error_text: rgba(0xFF, 0x99, 0xA4, 1.0),
        }
    } else {
        Palette {
            fallback_bg: rgba(0xF3, 0xF3, 0xF3, 1.0),
            card_bg: rgba(0xFF, 0xFF, 0xFF, 0.72),
            card_border: rgba(0x00, 0x00, 0x00, 0.08),
            divider: rgba(0x00, 0x00, 0x00, 0.06),
            text_primary: rgba(0x1A, 0x1A, 0x1A, 0.96),
            text_secondary: rgba(0x5A, 0x5A, 0x5A, 0.90),
            accent: rgba(0x00, 0x80, 0x69, 1.0),
            accent_hover: rgba(0x00, 0x96, 0x7B, 1.0),
            accent_pressed: rgba(0x00, 0x6B, 0x58, 1.0),
            accent_text: rgba(0xFF, 0xFF, 0xFF, 1.0),
            pill_bg: rgba(0x00, 0x80, 0x69, 0.12),
            pill_text: rgba(0x00, 0x6B, 0x58, 1.0),
            danger: rgba(0xC4, 0x2B, 0x1C, 1.0),
            danger_hover: rgba(0xB2, 0x24, 0x16, 1.0),
            danger_pressed: rgba(0x96, 0x1D, 0x11, 1.0),
            sec_bg: rgba(0xFF, 0xFF, 0xFF, 0.75),
            sec_hover: rgba(0xFF, 0xFF, 0xFF, 0.95),
            sec_pressed: rgba(0xF5, 0xF5, 0xF5, 0.85),
            sec_border: rgba(0x00, 0x00, 0x00, 0.10),
            toggle_off_border: rgba(0x66, 0x66, 0x66, 0.85),
            toggle_off_thumb: rgba(0x55, 0x55, 0x55, 0.95),
            toggle_on_thumb: rgba(0xFF, 0xFF, 0xFF, 1.0),
            row_hover: rgba(0x00, 0x00, 0x00, 0.035),
            progress_track: rgba(0x00, 0x00, 0x00, 0.09),
            progress_fill: rgba(0x00, 0x80, 0x69, 1.0),
            error_bg: rgba(0xC4, 0x2B, 0x1C, 0.12),
            error_text: rgba(0xA6, 0x1E, 0x12, 1.0),
        }
    }
}

struct Gfx {
    d2d: ID2D1Factory,
    _dwrite: IDWriteFactory,
    rt: Option<ID2D1HwndRenderTarget>,
    logo: Option<ID2D1Bitmap>,
    fmt_title: IDWriteTextFormat,
    fmt_badge: IDWriteTextFormat,
    fmt_sub: IDWriteTextFormat,
    fmt_row_title: IDWriteTextFormat,
    fmt_row_desc: IDWriteTextFormat,
    fmt_btn: IDWriteTextFormat,
    fmt_path: IDWriteTextFormat,
    fmt_status: IDWriteTextFormat,
}

impl Gfx {
    fn new() -> windows::core::Result<Self> {
        unsafe {
            let d2d: ID2D1Factory = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, None)?;
            let dwrite: IDWriteFactory = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED)?;

            let mk = |size: f32, weight, align, wrap| -> windows::core::Result<IDWriteTextFormat> {
                let fmt = dwrite.CreateTextFormat(
                    w!("Segoe UI Variable"),
                    None,
                    weight,
                    DWRITE_FONT_STYLE_NORMAL,
                    DWRITE_FONT_STRETCH_NORMAL,
                    size,
                    w!(""),
                )?;
                let _ = fmt.SetTextAlignment(align);
                let _ = fmt.SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
                let _ = fmt.SetWordWrapping(wrap);
                if wrap == DWRITE_WORD_WRAPPING_NO_WRAP {
                    let trimming = DWRITE_TRIMMING {
                        granularity: DWRITE_TRIMMING_GRANULARITY_CHARACTER,
                        delimiter: 0,
                        delimiterCount: 0,
                    };
                    let _ = fmt.SetTrimming(&trimming, None);
                }
                Ok(fmt)
            };

            Ok(Self {
                fmt_title: mk(
                    22.0,
                    DWRITE_FONT_WEIGHT_SEMI_BOLD,
                    DWRITE_TEXT_ALIGNMENT_CENTER,
                    DWRITE_WORD_WRAPPING_NO_WRAP,
                )?,
                fmt_badge: mk(
                    12.0,
                    DWRITE_FONT_WEIGHT_SEMI_BOLD,
                    DWRITE_TEXT_ALIGNMENT_CENTER,
                    DWRITE_WORD_WRAPPING_NO_WRAP,
                )?,
                fmt_sub: mk(
                    13.0,
                    DWRITE_FONT_WEIGHT_NORMAL,
                    DWRITE_TEXT_ALIGNMENT_CENTER,
                    DWRITE_WORD_WRAPPING_WRAP,
                )?,
                fmt_row_title: mk(
                    14.0,
                    DWRITE_FONT_WEIGHT_SEMI_BOLD,
                    DWRITE_TEXT_ALIGNMENT_LEADING,
                    DWRITE_WORD_WRAPPING_NO_WRAP,
                )?,
                fmt_row_desc: mk(
                    12.0,
                    DWRITE_FONT_WEIGHT_NORMAL,
                    DWRITE_TEXT_ALIGNMENT_LEADING,
                    DWRITE_WORD_WRAPPING_WRAP,
                )?,
                fmt_btn: mk(
                    14.0,
                    DWRITE_FONT_WEIGHT_SEMI_BOLD,
                    DWRITE_TEXT_ALIGNMENT_CENTER,
                    DWRITE_WORD_WRAPPING_NO_WRAP,
                )?,
                fmt_path: mk(
                    12.0,
                    DWRITE_FONT_WEIGHT_NORMAL,
                    DWRITE_TEXT_ALIGNMENT_LEADING,
                    DWRITE_WORD_WRAPPING_NO_WRAP,
                )?,
                fmt_status: mk(
                    13.0,
                    DWRITE_FONT_WEIGHT_NORMAL,
                    DWRITE_TEXT_ALIGNMENT_TRAILING,
                    DWRITE_WORD_WRAPPING_NO_WRAP,
                )?,
                d2d,
                _dwrite: dwrite,
                rt: None,
                logo: None,
            })
        }
    }

    fn ensure_target(&mut self, hwnd: HWND, dpi: f32) -> windows::core::Result<()> {
        if self.rt.is_some() {
            return Ok(());
        }
        unsafe {
            let mut rc = RECT::default();
            let _ = GetClientRect(hwnd, &mut rc);
            let width = (rc.right - rc.left).max(1) as u32;
            let height = (rc.bottom - rc.top).max(1) as u32;

            let rt_props = D2D1_RENDER_TARGET_PROPERTIES {
                r#type: D2D1_RENDER_TARGET_TYPE_DEFAULT,
                pixelFormat: D2D1_PIXEL_FORMAT {
                    format: DXGI_FORMAT_B8G8R8A8_UNORM,
                    alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
                },
                dpiX: dpi,
                dpiY: dpi,
                ..Default::default()
            };
            let hwnd_props = D2D1_HWND_RENDER_TARGET_PROPERTIES {
                hwnd,
                pixelSize: D2D_SIZE_U { width, height },
                presentOptions: D2D1_PRESENT_OPTIONS_NONE,
            };
            let rt = self.d2d.CreateHwndRenderTarget(&rt_props, &hwnd_props)?;
            self.logo = load_png_bitmap(&rt, LOGO_PNG).ok();
            self.rt = Some(rt);
        }
        Ok(())
    }

    fn resize(&mut self, width: u32, height: u32, dpi: f32) {
        if let Some(rt) = &self.rt {
            unsafe {
                rt.SetDpi(dpi, dpi);
                let _ = rt.Resize(&D2D_SIZE_U {
                    width: width.max(1),
                    height: height.max(1),
                });
            }
        }
    }

    fn drop_target(&mut self) {
        self.logo = None;
        self.rt = None;
    }
}

fn load_png_bitmap(rt: &ID2D1HwndRenderTarget, bytes: &[u8]) -> windows::core::Result<ID2D1Bitmap> {
    unsafe {
        let wic: IWICImagingFactory =
            CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER)?;
        let stream = wic.CreateStream()?;
        stream.InitializeFromMemory(bytes)?;
        let decoder =
            wic.CreateDecoderFromStream(&stream, std::ptr::null(), WICDecodeMetadataCacheOnLoad)?;
        let frame = decoder.GetFrame(0)?;
        let converter = wic.CreateFormatConverter()?;
        converter.Initialize(
            &frame,
            &GUID_WICPixelFormat32bppPBGRA,
            WICBitmapDitherTypeNone,
            None,
            0.0,
            WICBitmapPaletteTypeCustom,
        )?;
        rt.CreateBitmapFromWicBitmap(&converter, None)
    }
}

pub struct AppConfig {
    pub mode: Mode,
    pub exe_path: PathBuf,
    pub payload: Option<PayloadInfo>,
    pub existing: Option<ExistingInstall>,
    pub strings: Strings,
}

struct AppState {
    hwnd: HWND,
    dpi: f32,
    dark: bool,
    mica: bool,
    mode: Mode,
    strings: Strings,
    exe_path: PathBuf,
    payload: Option<PayloadInfo>,
    existing_version: Option<String>,
    new_version: String,

    install_dir: PathBuf,
    desktop_shortcut: bool,
    start_with_windows: bool,
    folder_expanded: bool,
    keep_data: bool,

    stage: Stage,
    hovered: Option<ControlId>,
    pressed: Option<ControlId>,
    tracking_mouse: bool,
    hit_boxes: Vec<HitBox>,

    progress_queue: Arc<Mutex<Vec<ProgressEvent>>>,
    gfx: Option<Gfx>,
}

impl AppState {
    fn desired_height_dip(&self) -> f32 {
        match (&self.mode, &self.stage) {
            (Mode::Uninstall, Stage::Ready) => 400.0,
            (Mode::Install | Mode::Update, Stage::Ready) => {
                if self.folder_expanded {
                    530.0
                } else {
                    472.0
                }
            }
            (_, Stage::Working { .. }) => 332.0,
            (_, Stage::Done) => 348.0,
            (_, Stage::Error(_)) => 364.0,
        }
    }

    fn sync_window_height(&self) {
        let w_px = (WIN_WIDTH_DIP * self.dpi / 96.0).round() as i32;
        let h_px = (self.desired_height_dip() * self.dpi / 96.0).round() as i32;
        let mut rc = RECT {
            left: 0,
            top: 0,
            right: w_px,
            bottom: h_px,
        };
        unsafe {
            let _ = AdjustWindowRectExForDpi(
                &mut rc,
                WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | WS_CLIPCHILDREN,
                false,
                Default::default(),
                self.dpi as u32,
            );
            let _ = SetWindowPos(
                self.hwnd,
                None,
                0,
                0,
                rc.right - rc.left,
                rc.bottom - rc.top,
                SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE,
            );
        }
    }

    fn apply_dwm(&mut self) {
        unsafe {
            let dark_val: i32 = if self.dark { 1 } else { 0 };
            let _ = DwmSetWindowAttribute(
                self.hwnd,
                DWMWA_USE_IMMERSIVE_DARK_MODE,
                &dark_val as *const _ as *const _,
                std::mem::size_of::<i32>() as u32,
            );

            let corner = DWMWCP_ROUND;
            let _ = DwmSetWindowAttribute(
                self.hwnd,
                DWMWA_WINDOW_CORNER_PREFERENCE,
                &corner as *const _ as *const _,
                std::mem::size_of_val(&corner) as u32,
            );

            let backdrop = DWMSBT_MAINWINDOW;
            let mica_ok = DwmSetWindowAttribute(
                self.hwnd,
                DWMWA_SYSTEMBACKDROP_TYPE,
                &backdrop as *const _ as *const _,
                std::mem::size_of_val(&backdrop) as u32,
            )
            .is_ok();
            self.mica = mica_ok;
            if mica_ok {
                let margins = MARGINS {
                    cxLeftWidth: -1,
                    cxRightWidth: -1,
                    cyTopHeight: -1,
                    cyBottomHeight: -1,
                };
                let _ = DwmExtendFrameIntoClientArea(self.hwnd, &margins);
            }
        }
    }

    fn invalidate(&self) {
        unsafe {
            let _ = InvalidateRect(Some(self.hwnd), None, false);
        }
    }

    fn badge_text(&self) -> String {
        match self.mode {
            Mode::Update => {
                if let Some(old) = &self.existing_version {
                    if !old.is_empty() && old != &self.new_version {
                        return format!("v{old}  →  v{}", self.new_version);
                    }
                }
                format!("v{}", self.new_version)
            }
            Mode::Install => format!("v{}", self.new_version),
            Mode::Uninstall => {
                if let Some(old) = &self.existing_version {
                    if !old.is_empty() {
                        return format!("v{old}");
                    }
                }
                String::new()
            }
        }
    }

    fn start_primary_action(&mut self) {
        match self.stage {
            Stage::Ready => match self.mode {
                Mode::Install | Mode::Update => self.begin_install(),
                Mode::Uninstall => self.begin_uninstall(),
            },
            Stage::Done => {
                if self.mode != Mode::Uninstall {
                    install::launch_winzap(&self.install_dir);
                }
                unsafe {
                    let _ = DestroyWindow(self.hwnd);
                }
            }
            Stage::Error(_) => unsafe {
                let _ = DestroyWindow(self.hwnd);
            },
            Stage::Working { .. } => {}
        }
    }

    fn begin_install(&mut self) {
        let Some(info) = self.payload.clone() else {
            self.stage = Stage::Error(self.strings.no_payload_error.to_string());
            self.sync_window_height();
            self.invalidate();
            return;
        };

        self.stage = Stage::Working {
            status: self.strings.status_closing.to_string(),
            progress: 0.03,
        };
        self.hovered = None;
        self.pressed = None;
        self.sync_window_height();
        self.invalidate();

        let exe_path = self.exe_path.clone();
        let opts = InstallOptions {
            install_dir: self.install_dir.clone(),
            desktop_shortcut: self.desktop_shortcut,
            start_with_windows: self.start_with_windows,
        };
        let queue = Arc::clone(&self.progress_queue);
        let hwnd_raw = self.hwnd.0 as usize;

        std::thread::spawn(move || {
            // Told of a failure by the events.
            let _ = install::run_install(&exe_path, &info, &opts, |evt| {
                if let Ok(mut q) = queue.lock() {
                    q.push(evt);
                }
                unsafe {
                    let _ = PostMessageW(
                        Some(HWND(hwnd_raw as *mut _)),
                        WM_PROGRESS,
                        WPARAM(0),
                        LPARAM(0),
                    );
                }
            });
        });
    }

    fn begin_uninstall(&mut self) {
        self.stage = Stage::Working {
            status: self.strings.status_closing.to_string(),
            progress: 0.05,
        };
        self.hovered = None;
        self.pressed = None;
        self.sync_window_height();
        self.invalidate();

        let dir = self.install_dir.clone();
        let keep = self.keep_data;
        let queue = Arc::clone(&self.progress_queue);
        let hwnd_raw = self.hwnd.0 as usize;

        std::thread::spawn(move || {
            install::run_uninstall(&dir, keep, |evt| {
                if let Ok(mut q) = queue.lock() {
                    q.push(evt);
                }
                unsafe {
                    let _ = PostMessageW(
                        Some(HWND(hwnd_raw as *mut _)),
                        WM_PROGRESS,
                        WPARAM(0),
                        LPARAM(0),
                    );
                }
            });
        });
    }

    fn drain_progress(&mut self) {
        let events: Vec<ProgressEvent> = {
            let Ok(mut q) = self.progress_queue.lock() else {
                return;
            };
            std::mem::take(&mut *q)
        };
        let mut height_changed = false;
        for evt in events {
            match evt {
                ProgressEvent::Closing => {
                    self.stage = Stage::Working {
                        status: self.strings.status_closing.to_string(),
                        progress: 0.05,
                    };
                }
                ProgressEvent::Extracting(frac) => {
                    let pct = (frac * 100.0).round() as u32;
                    self.stage = Stage::Working {
                        status: format!("{} {pct}%", self.strings.status_extracting),
                        progress: 0.08 + frac * 0.84,
                    };
                }
                ProgressEvent::Finishing => {
                    self.stage = Stage::Working {
                        status: self.strings.status_finishing.to_string(),
                        progress: 0.95,
                    };
                }
                ProgressEvent::Removing(frac) => {
                    self.stage = Stage::Working {
                        status: self.strings.status_removing.to_string(),
                        progress: frac.clamp(0.05, 1.0),
                    };
                }
                ProgressEvent::Done => {
                    self.stage = Stage::Done;
                    height_changed = true;
                }
                ProgressEvent::Failed(msg) => {
                    // An update that fails leaves the version before in place.
                    self.stage = Stage::Error(if self.mode == Mode::Update {
                        format!("{} ({msg})", self.strings.error_old_kept)
                    } else {
                        msg
                    });
                    height_changed = true;
                }
            }
        }
        if height_changed {
            self.sync_window_height();
        }
        self.invalidate();
    }

    fn on_click(&mut self, id: ControlId) {
        match id {
            ControlId::ToggleDesktop => {
                self.desktop_shortcut = !self.desktop_shortcut;
                self.invalidate();
            }
            ControlId::ToggleStartup => {
                self.start_with_windows = !self.start_with_windows;
                self.invalidate();
            }
            ControlId::ExpandFolder => {
                self.folder_expanded = !self.folder_expanded;
                self.sync_window_height();
                self.invalidate();
            }
            ControlId::BrowseFolder => {
                if let Some(chosen) = install::pick_folder(self.hwnd, &self.install_dir) {
                    // Append \WinZap if user picked a parent folder like D:\Apps.
                    let last = chosen
                        .file_name()
                        .map(|n| n.to_string_lossy().to_string())
                        .unwrap_or_default();
                    self.install_dir = if last.eq_ignore_ascii_case(install::APP_NAME) {
                        chosen
                    } else {
                        chosen.join(install::APP_NAME)
                    };
                    self.invalidate();
                }
            }
            ControlId::ToggleKeepData => {
                self.keep_data = !self.keep_data;
                self.invalidate();
            }
            ControlId::PrimaryBtn => self.start_primary_action(),
            ControlId::SecondaryBtn => unsafe {
                let _ = DestroyWindow(self.hwnd);
            },
        }
    }

    fn hit_test(&self, x_dip: f32, y_dip: f32) -> Option<ControlId> {
        for hb in &self.hit_boxes {
            if x_dip >= hb.rect.left
                && x_dip <= hb.rect.right
                && y_dip >= hb.rect.top
                && y_dip <= hb.rect.bottom
            {
                return Some(hb.id);
            }
        }
        None
    }

    fn paint(&mut self) {
        let Some(mut gfx_owned) = self.gfx.take() else {
            return;
        };
        if gfx_owned.ensure_target(self.hwnd, self.dpi).is_err() {
            self.gfx = Some(gfx_owned);
            return;
        }
        let Some(rt) = gfx_owned.rt.clone() else {
            self.gfx = Some(gfx_owned);
            return;
        };
        let gfx = &mut gfx_owned;
        let pal = palette(self.dark);

        let mut rc = RECT::default();
        unsafe {
            let _ = GetClientRect(self.hwnd, &mut rc);
        }
        let w = ((rc.right - rc.left) as f32 * 96.0 / self.dpi).max(WIN_WIDTH_DIP);
        let h = ((rc.bottom - rc.top) as f32 * 96.0 / self.dpi).max(200.0);

        self.hit_boxes.clear();

        unsafe {
            rt.BeginDraw();
            if self.mica {
                rt.Clear(Some(&D2D1_COLOR_F {
                    r: 0.0,
                    g: 0.0,
                    b: 0.0,
                    a: 0.0,
                }));
            } else {
                rt.Clear(Some(&pal.fallback_bg));
            }

            let brush = |c: D2D1_COLOR_F| -> Option<ID2D1SolidColorBrush> {
                rt.CreateSolidColorBrush(&c, None).ok()
            };

            let pad = 24.0f32;
            let content_w = w - pad * 2.0;

            // --- Header: Logo + Title + Version badge + Subtitle ---
            let mut y = 20.0f32;
            let logo_size = 64.0f32;
            if let Some(bmp) = &gfx.logo {
                let dst = D2D_RECT_F {
                    left: (w - logo_size) * 0.5,
                    top: y,
                    right: (w + logo_size) * 0.5,
                    bottom: y + logo_size,
                };
                rt.DrawBitmap(
                    bmp,
                    Some(&dst),
                    1.0,
                    D2D1_BITMAP_INTERPOLATION_MODE_LINEAR,
                    None,
                );
            }
            y += logo_size + 12.0;

            let title = match (&self.stage, self.mode) {
                (Stage::Done, Mode::Install) => self.strings.done_installed_title,
                (Stage::Done, Mode::Update) => self.strings.done_updated_title,
                (Stage::Done, Mode::Uninstall) => self.strings.done_uninstalled_title,
                (Stage::Error(_), _) => self.strings.error_title,
                (_, Mode::Uninstall) => self.strings.window_title_uninstall,
                (_, Mode::Update) => self.strings.window_title_update,
                (_, Mode::Install) => self.strings.window_title_install,
            };

            if let Some(b) = brush(pal.text_primary) {
                draw_text(
                    &rt,
                    title,
                    &gfx.fmt_title,
                    D2D_RECT_F {
                        left: pad,
                        top: y,
                        right: w - pad,
                        bottom: y + 30.0,
                    },
                    &b,
                );
            }
            y += 32.0;

            // Version pill badge
            let badge = self.badge_text();
            if !badge.is_empty() && !matches!(self.stage, Stage::Error(_)) {
                let pill_w = (badge.chars().count() as f32 * 7.2 + 24.0).clamp(64.0, 210.0);
                let pill_h = 22.0f32;
                let pill_rect = D2D_RECT_F {
                    left: (w - pill_w) * 0.5,
                    top: y + 2.0,
                    right: (w + pill_w) * 0.5,
                    bottom: y + 2.0 + pill_h,
                };
                if let Some(b) = brush(pal.pill_bg) {
                    rt.FillRoundedRectangle(
                        &D2D1_ROUNDED_RECT {
                            rect: pill_rect,
                            radiusX: 11.0,
                            radiusY: 11.0,
                        },
                        &b,
                    );
                }
                if let Some(b) = brush(pal.pill_text) {
                    draw_text(&rt, &badge, &gfx.fmt_badge, pill_rect, &b);
                }
                y += pill_h + 10.0;
            } else {
                y += 4.0;
            }

            // Subtitle
            let sub = match (&self.stage, self.mode) {
                (Stage::Done, Mode::Uninstall) => {
                    if self.keep_data {
                        self.strings.done_uninstalled_kept
                    } else {
                        self.strings.done_uninstalled_wiped
                    }
                }
                (Stage::Done, _) => self.strings.done_installed_sub,
                (Stage::Error(msg), _) => msg.as_str(),
                (_, Mode::Update) => self.strings.subtitle_update,
                (_, Mode::Uninstall) => self.strings.subtitle_uninstall,
                (_, Mode::Install) => self.strings.subtitle_install,
            };

            if let Stage::Error(_) = &self.stage {
                let err_box = D2D_RECT_F {
                    left: pad,
                    top: y + 6.0,
                    right: w - pad,
                    bottom: y + 76.0,
                };
                if let Some(b) = brush(pal.error_bg) {
                    rt.FillRoundedRectangle(
                        &D2D1_ROUNDED_RECT {
                            rect: err_box,
                            radiusX: 8.0,
                            radiusY: 8.0,
                        },
                        &b,
                    );
                }
                if let Some(b) = brush(pal.error_text) {
                    draw_text(
                        &rt,
                        sub,
                        &gfx.fmt_sub,
                        D2D_RECT_F {
                            left: err_box.left + 12.0,
                            top: err_box.top + 8.0,
                            right: err_box.right - 12.0,
                            bottom: err_box.bottom - 8.0,
                        },
                        &b,
                    );
                }
            } else if let Some(b) = brush(pal.text_secondary) {
                draw_text(
                    &rt,
                    sub,
                    &gfx.fmt_sub,
                    D2D_RECT_F {
                        left: pad + 8.0,
                        top: y,
                        right: w - pad - 8.0,
                        bottom: y + 36.0,
                    },
                    &b,
                );
            }
            y += 46.0;

            // --- Stage-specific middle body ---
            match &self.stage {
                Stage::Ready => {
                    if self.mode == Mode::Uninstall {
                        let card_h = 76.0f32;
                        let card_rect = D2D_RECT_F {
                            left: pad,
                            top: y,
                            right: pad + content_w,
                            bottom: y + card_h,
                        };
                        draw_card(&rt, card_rect, &pal);
                        self.draw_toggle_row(
                            &rt,
                            gfx,
                            &pal,
                            card_rect,
                            ControlId::ToggleKeepData,
                            self.strings.keep_data,
                            self.strings.keep_data_desc,
                            self.keep_data,
                        );
                    } else {
                        let row_h = 66.0f32;
                        let folder_header_h = 44.0f32;
                        let folder_body_h = if self.folder_expanded { 58.0 } else { 0.0 };
                        let card_h = row_h * 2.0 + folder_header_h + folder_body_h;
                        let card_rect = D2D_RECT_F {
                            left: pad,
                            top: y,
                            right: pad + content_w,
                            bottom: y + card_h,
                        };
                        draw_card(&rt, card_rect, &pal);

                        // Row 1: Desktop shortcut
                        let r1 = D2D_RECT_F {
                            left: card_rect.left,
                            top: card_rect.top,
                            right: card_rect.right,
                            bottom: card_rect.top + row_h,
                        };
                        self.draw_toggle_row(
                            &rt,
                            gfx,
                            &pal,
                            r1,
                            ControlId::ToggleDesktop,
                            self.strings.desktop_shortcut,
                            self.strings.desktop_shortcut_desc,
                            self.desktop_shortcut,
                        );

                        draw_divider(
                            &rt,
                            card_rect.left + 14.0,
                            card_rect.right - 14.0,
                            r1.bottom,
                            &pal,
                        );

                        // Row 2: Start with Windows
                        let r2 = D2D_RECT_F {
                            left: card_rect.left,
                            top: r1.bottom,
                            right: card_rect.right,
                            bottom: r1.bottom + row_h,
                        };
                        self.draw_toggle_row(
                            &rt,
                            gfx,
                            &pal,
                            r2,
                            ControlId::ToggleStartup,
                            self.strings.start_with_windows,
                            self.strings.start_with_windows_desc,
                            self.start_with_windows,
                        );

                        draw_divider(
                            &rt,
                            card_rect.left + 14.0,
                            card_rect.right - 14.0,
                            r2.bottom,
                            &pal,
                        );

                        // Row 3: Expandable Install location
                        let r3 = D2D_RECT_F {
                            left: card_rect.left,
                            top: r2.bottom,
                            right: card_rect.right,
                            bottom: r2.bottom + folder_header_h,
                        };
                        self.hit_boxes.push(HitBox {
                            id: ControlId::ExpandFolder,
                            rect: r3,
                        });
                        if self.hovered == Some(ControlId::ExpandFolder) {
                            if let Some(b) = brush(pal.row_hover) {
                                rt.FillRoundedRectangle(
                                    &D2D1_ROUNDED_RECT {
                                        rect: D2D_RECT_F {
                                            left: r3.left + 2.0,
                                            top: r3.top + 2.0,
                                            right: r3.right - 2.0,
                                            bottom: r3.bottom - 2.0,
                                        },
                                        radiusX: 6.0,
                                        radiusY: 6.0,
                                    },
                                    &b,
                                );
                            }
                        }
                        if let Some(b) = brush(pal.text_primary) {
                            draw_text(
                                &rt,
                                self.strings.customize_folder,
                                &gfx.fmt_row_title,
                                D2D_RECT_F {
                                    left: r3.left + 16.0,
                                    top: r3.top,
                                    right: r3.right - 44.0,
                                    bottom: r3.bottom,
                                },
                                &b,
                            );
                        }
                        // Chevron
                        let chev = if self.folder_expanded { "▴" } else { "▾" };
                        if let Some(b) = brush(pal.text_secondary) {
                            draw_text(
                                &rt,
                                chev,
                                &gfx.fmt_status,
                                D2D_RECT_F {
                                    left: r3.right - 40.0,
                                    top: r3.top,
                                    right: r3.right - 16.0,
                                    bottom: r3.bottom,
                                },
                                &b,
                            );
                        }

                        if self.folder_expanded {
                            let fb = D2D_RECT_F {
                                left: card_rect.left + 14.0,
                                top: r3.bottom + 4.0,
                                right: card_rect.right - 14.0,
                                bottom: r3.bottom + folder_body_h - 12.0,
                            };
                            // As its word needs, about eight to a letter.
                            let letters = self.strings.browse.chars().count() as f32;
                            let browse_w = (letters * 8.0 + 20.0).max(88.0);
                            let path_rect = D2D_RECT_F {
                                left: fb.left,
                                top: fb.top + 4.0,
                                right: fb.right - browse_w - 8.0,
                                bottom: fb.bottom - 4.0,
                            };
                            if let Some(b) = brush(pal.sec_bg) {
                                rt.FillRoundedRectangle(
                                    &D2D1_ROUNDED_RECT {
                                        rect: path_rect,
                                        radiusX: 5.0,
                                        radiusY: 5.0,
                                    },
                                    &b,
                                );
                            }
                            if let Some(b) = brush(pal.sec_border) {
                                rt.DrawRoundedRectangle(
                                    &D2D1_ROUNDED_RECT {
                                        rect: path_rect,
                                        radiusX: 5.0,
                                        radiusY: 5.0,
                                    },
                                    &b,
                                    1.0,
                                    None,
                                );
                            }
                            let dir_text = self.install_dir.display().to_string();
                            if let Some(b) = brush(pal.text_secondary) {
                                draw_text(
                                    &rt,
                                    &dir_text,
                                    &gfx.fmt_path,
                                    D2D_RECT_F {
                                        left: path_rect.left + 10.0,
                                        top: path_rect.top,
                                        right: path_rect.right - 8.0,
                                        bottom: path_rect.bottom,
                                    },
                                    &b,
                                );
                            }

                            let browse_rect = D2D_RECT_F {
                                left: fb.right - browse_w,
                                top: fb.top + 4.0,
                                right: fb.right,
                                bottom: fb.bottom - 4.0,
                            };
                            self.draw_button(
                                &rt,
                                gfx,
                                &pal,
                                browse_rect,
                                ControlId::BrowseFolder,
                                self.strings.browse,
                                ButtonKind::Secondary,
                            );
                        }
                    }
                }
                Stage::Working { status, progress } => {
                    let bar_y = y + 18.0;
                    let track_rect = D2D_RECT_F {
                        left: pad,
                        top: bar_y,
                        right: pad + content_w,
                        bottom: bar_y + 6.0,
                    };
                    if let Some(b) = brush(pal.progress_track) {
                        rt.FillRoundedRectangle(
                            &D2D1_ROUNDED_RECT {
                                rect: track_rect,
                                radiusX: 3.0,
                                radiusY: 3.0,
                            },
                            &b,
                        );
                    }
                    let fill_w = (content_w * progress.clamp(0.02, 1.0)).max(12.0);
                    let fill_rect = D2D_RECT_F {
                        left: pad,
                        top: bar_y,
                        right: pad + fill_w,
                        bottom: bar_y + 6.0,
                    };
                    if let Some(b) = brush(pal.progress_fill) {
                        rt.FillRoundedRectangle(
                            &D2D1_ROUNDED_RECT {
                                rect: fill_rect,
                                radiusX: 3.0,
                                radiusY: 3.0,
                            },
                            &b,
                        );
                    }
                    if let Some(b) = brush(pal.text_secondary) {
                        draw_text(
                            &rt,
                            status,
                            &gfx.fmt_sub,
                            D2D_RECT_F {
                                left: pad,
                                top: bar_y + 14.0,
                                right: pad + content_w,
                                bottom: bar_y + 38.0,
                            },
                            &b,
                        );
                    }
                }
                Stage::Done => {
                    // Crisp green checkmark badge
                    let cx = w * 0.5;
                    let cy = y + 16.0;
                    let r = 18.0f32;
                    if let Some(b) = brush(pal.pill_bg) {
                        rt.FillEllipse(
                            &D2D1_ELLIPSE {
                                point: pt(cx, cy),
                                radiusX: r,
                                radiusY: r,
                            },
                            &b,
                        );
                    }
                    if let Some(b) = brush(pal.progress_fill) {
                        rt.DrawLine(
                            pt(cx - 7.5, cy + 0.5),
                            pt(cx - 2.0, cy + 6.0),
                            &b,
                            2.4,
                            None,
                        );
                        rt.DrawLine(
                            pt(cx - 2.0, cy + 6.0),
                            pt(cx + 8.0, cy - 5.5),
                            &b,
                            2.4,
                            None,
                        );
                    }
                }
                Stage::Error(_) => {}
            }

            // --- Bottom Action Bar ---
            let btn_h = 38.0f32;
            let btn_y = h - pad - btn_h;
            match &self.stage {
                Stage::Ready => {
                    let gap = 10.0f32;
                    let cancel_w = 116.0f32;

                    let sec_rect = D2D_RECT_F {
                        left: pad,
                        top: btn_y,
                        right: pad + cancel_w,
                        bottom: btn_y + btn_h,
                    };
                    let pri_rect = D2D_RECT_F {
                        left: sec_rect.right + gap,
                        top: btn_y,
                        right: pad + content_w,
                        bottom: btn_y + btn_h,
                    };

                    let (pri_label, pri_kind) = match self.mode {
                        Mode::Install => (self.strings.install_btn, ButtonKind::Accent),
                        Mode::Update => (self.strings.update_btn, ButtonKind::Accent),
                        Mode::Uninstall => (self.strings.uninstall_btn, ButtonKind::Danger),
                    };

                    self.draw_button(
                        &rt,
                        gfx,
                        &pal,
                        sec_rect,
                        ControlId::SecondaryBtn,
                        self.strings.cancel_btn,
                        ButtonKind::Secondary,
                    );
                    self.draw_button(
                        &rt,
                        gfx,
                        &pal,
                        pri_rect,
                        ControlId::PrimaryBtn,
                        pri_label,
                        pri_kind,
                    );
                }
                Stage::Done => {
                    if self.mode == Mode::Uninstall {
                        let rect = D2D_RECT_F {
                            left: pad,
                            top: btn_y,
                            right: pad + content_w,
                            bottom: btn_y + btn_h,
                        };
                        self.draw_button(
                            &rt,
                            gfx,
                            &pal,
                            rect,
                            ControlId::PrimaryBtn,
                            self.strings.close_btn,
                            ButtonKind::Accent,
                        );
                    } else {
                        let gap = 10.0f32;
                        let close_w = 116.0f32;
                        let sec_rect = D2D_RECT_F {
                            left: pad,
                            top: btn_y,
                            right: pad + close_w,
                            bottom: btn_y + btn_h,
                        };
                        let pri_rect = D2D_RECT_F {
                            left: sec_rect.right + gap,
                            top: btn_y,
                            right: pad + content_w,
                            bottom: btn_y + btn_h,
                        };
                        self.draw_button(
                            &rt,
                            gfx,
                            &pal,
                            sec_rect,
                            ControlId::SecondaryBtn,
                            self.strings.close_btn,
                            ButtonKind::Secondary,
                        );
                        self.draw_button(
                            &rt,
                            gfx,
                            &pal,
                            pri_rect,
                            ControlId::PrimaryBtn,
                            self.strings.launch_btn,
                            ButtonKind::Accent,
                        );
                    }
                }
                Stage::Error(_) => {
                    let rect = D2D_RECT_F {
                        left: pad,
                        top: btn_y,
                        right: pad + content_w,
                        bottom: btn_y + btn_h,
                    };
                    self.draw_button(
                        &rt,
                        gfx,
                        &pal,
                        rect,
                        ControlId::PrimaryBtn,
                        self.strings.close_btn,
                        ButtonKind::Secondary,
                    );
                }
                Stage::Working { .. } => {}
            }

            if rt.EndDraw(None, None).is_err() {
                gfx.drop_target();
            }
        }
        self.gfx = Some(gfx_owned);
    }

    #[allow(clippy::too_many_arguments)]
    fn draw_toggle_row(
        &mut self,
        rt: &ID2D1HwndRenderTarget,
        gfx: &Gfx,
        pal: &Palette,
        rect: D2D_RECT_F,
        id: ControlId,
        title: &str,
        desc: &str,
        checked: bool,
    ) {
        self.hit_boxes.push(HitBox { id, rect });
        unsafe {
            if self.hovered == Some(id) {
                if let Ok(b) = rt.CreateSolidColorBrush(&pal.row_hover, None) {
                    rt.FillRoundedRectangle(
                        &D2D1_ROUNDED_RECT {
                            rect: D2D_RECT_F {
                                left: rect.left + 2.0,
                                top: rect.top + 2.0,
                                right: rect.right - 2.0,
                                bottom: rect.bottom - 2.0,
                            },
                            radiusX: 6.0,
                            radiusY: 6.0,
                        },
                        &b,
                    );
                }
            }

            let text_right = rect.right - 72.0;
            let mid_y = (rect.top + rect.bottom) * 0.5;
            if let Ok(b) = rt.CreateSolidColorBrush(&pal.text_primary, None) {
                draw_text(
                    rt,
                    title,
                    &gfx.fmt_row_title,
                    D2D_RECT_F {
                        left: rect.left + 16.0,
                        top: rect.top + 8.0,
                        right: text_right,
                        bottom: rect.top + 28.0,
                    },
                    &b,
                );
            }
            if let Ok(b) = rt.CreateSolidColorBrush(&pal.text_secondary, None) {
                draw_text(
                    rt,
                    desc,
                    &gfx.fmt_row_desc,
                    D2D_RECT_F {
                        left: rect.left + 16.0,
                        top: rect.top + 28.0,
                        right: text_right,
                        bottom: rect.bottom - 6.0,
                    },
                    &b,
                );
            }

            // WinUI 3 ToggleSwitch (40 x 20 pill)
            let tw = 40.0f32;
            let th = 20.0f32;
            let tx = rect.right - 16.0 - tw;
            let ty = mid_y - th * 0.5;
            let pill = D2D1_ROUNDED_RECT {
                rect: D2D_RECT_F {
                    left: tx,
                    top: ty,
                    right: tx + tw,
                    bottom: ty + th,
                },
                radiusX: th * 0.5,
                radiusY: th * 0.5,
            };

            if checked {
                let fill = if self.hovered == Some(id) {
                    pal.accent_hover
                } else {
                    pal.accent
                };
                if let Ok(b) = rt.CreateSolidColorBrush(&fill, None) {
                    rt.FillRoundedRectangle(&pill, &b);
                }
                if let Ok(b) = rt.CreateSolidColorBrush(&pal.toggle_on_thumb, None) {
                    rt.FillEllipse(
                        &D2D1_ELLIPSE {
                            point: pt(tx + tw - 10.0, mid_y),
                            radiusX: 6.0,
                            radiusY: 6.0,
                        },
                        &b,
                    );
                }
            } else {
                if let Ok(b) = rt.CreateSolidColorBrush(&pal.toggle_off_border, None) {
                    rt.DrawRoundedRectangle(&pill, &b, 1.25, None);
                }
                if let Ok(b) = rt.CreateSolidColorBrush(&pal.toggle_off_thumb, None) {
                    rt.FillEllipse(
                        &D2D1_ELLIPSE {
                            point: pt(tx + 10.0, mid_y),
                            radiusX: 5.5,
                            radiusY: 5.5,
                        },
                        &b,
                    );
                }
            }
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn draw_button(
        &mut self,
        rt: &ID2D1HwndRenderTarget,
        gfx: &Gfx,
        pal: &Palette,
        rect: D2D_RECT_F,
        id: ControlId,
        label: &str,
        kind: ButtonKind,
    ) {
        self.hit_boxes.push(HitBox { id, rect });
        let is_pressed = self.pressed == Some(id);
        let is_hover = self.hovered == Some(id);

        let (bg, border, text_col) = match kind {
            ButtonKind::Accent => (
                if is_pressed {
                    pal.accent_pressed
                } else if is_hover {
                    pal.accent_hover
                } else {
                    pal.accent
                },
                None,
                pal.accent_text,
            ),
            ButtonKind::Danger => (
                if is_pressed {
                    pal.danger_pressed
                } else if is_hover {
                    pal.danger_hover
                } else {
                    pal.danger
                },
                None,
                pal.accent_text,
            ),
            ButtonKind::Secondary => (
                if is_pressed {
                    pal.sec_pressed
                } else if is_hover {
                    pal.sec_hover
                } else {
                    pal.sec_bg
                },
                Some(pal.sec_border),
                pal.text_primary,
            ),
        };

        let rr = D2D1_ROUNDED_RECT {
            rect,
            radiusX: 6.0,
            radiusY: 6.0,
        };
        unsafe {
            if let Ok(b) = rt.CreateSolidColorBrush(&bg, None) {
                rt.FillRoundedRectangle(&rr, &b);
            }
            if let Some(bc) = border {
                if let Ok(b) = rt.CreateSolidColorBrush(&bc, None) {
                    rt.DrawRoundedRectangle(&rr, &b, 1.0, None);
                }
            }
            if let Ok(b) = rt.CreateSolidColorBrush(&text_col, None) {
                draw_text(rt, label, &gfx.fmt_btn, rect, &b);
            }
        }
    }
}

#[derive(Clone, Copy)]
enum ButtonKind {
    Accent,
    Danger,
    Secondary,
}

unsafe fn draw_card(rt: &ID2D1HwndRenderTarget, rect: D2D_RECT_F, pal: &Palette) {
    let rr = D2D1_ROUNDED_RECT {
        rect,
        radiusX: 8.0,
        radiusY: 8.0,
    };
    if let Ok(b) = unsafe { rt.CreateSolidColorBrush(&pal.card_bg, None) } {
        unsafe { rt.FillRoundedRectangle(&rr, &b) };
    }
    if let Ok(b) = unsafe { rt.CreateSolidColorBrush(&pal.card_border, None) } {
        unsafe { rt.DrawRoundedRectangle(&rr, &b, 1.0, None) };
    }
}

unsafe fn draw_divider(rt: &ID2D1HwndRenderTarget, x1: f32, x2: f32, y: f32, pal: &Palette) {
    if let Ok(b) = unsafe { rt.CreateSolidColorBrush(&pal.divider, None) } {
        unsafe {
            rt.DrawLine(pt(x1, y), pt(x2, y), &b, 1.0, None);
        }
    }
}

unsafe fn draw_text(
    rt: &ID2D1HwndRenderTarget,
    text: &str,
    fmt: &IDWriteTextFormat,
    rect: D2D_RECT_F,
    brush: &ID2D1SolidColorBrush,
) {
    let wide: Vec<u16> = text.encode_utf16().collect();
    unsafe {
        rt.DrawText(
            &wide,
            fmt,
            &rect,
            brush,
            windows::Win32::Graphics::Direct2D::D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT,
            windows::Win32::Graphics::DirectWrite::DWRITE_MEASURING_MODE_NATURAL,
        );
    }
}

pub fn run(cfg: AppConfig) -> windows::core::Result<()> {
    unsafe {
        let _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
    }

    let existing_version = cfg.existing.as_ref().map(|e| e.version.clone());
    let new_version = cfg
        .payload
        .as_ref()
        .map(|p| p.manifest.version.clone())
        .unwrap_or_else(|| env!("CARGO_PKG_VERSION").to_string());

    let install_dir = cfg
        .existing
        .as_ref()
        .map(|e| e.install_dir.clone())
        .unwrap_or_else(default_install_dir);

    let desktop_shortcut = cfg
        .existing
        .as_ref()
        .map(|e| e.has_desktop_shortcut)
        .unwrap_or(false);
    let start_with_windows = cfg
        .existing
        .as_ref()
        .map(|e| e.start_with_windows)
        .unwrap_or(false);

    let title_str = match cfg.mode {
        Mode::Install => cfg.strings.window_title_install,
        Mode::Update => cfg.strings.window_title_update,
        Mode::Uninstall => cfg.strings.window_title_uninstall,
    };

    let state = Box::new(AppState {
        hwnd: HWND::default(),
        dpi: 96.0,
        dark: is_system_dark_mode(),
        mica: false,
        mode: cfg.mode,
        strings: cfg.strings,
        exe_path: cfg.exe_path,
        payload: cfg.payload,
        existing_version,
        new_version,
        install_dir,
        desktop_shortcut,
        start_with_windows,
        folder_expanded: false,
        keep_data: true,
        stage: Stage::Ready,
        hovered: None,
        pressed: None,
        tracking_mouse: false,
        hit_boxes: Vec::new(),
        progress_queue: Arc::new(Mutex::new(Vec::new())),
        gfx: None,
    });

    let state_ptr = Box::into_raw(state);

    unsafe {
        let hinst = GetModuleHandleW(None)?;
        let class_name = w!("WinZapFluentSetupClass");
        let icon = LoadIconW(Some(hinst.into()), PCWSTR(1 as *const u16)).ok();
        let wc = WNDCLASSEXW {
            cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
            lpfnWndProc: Some(wnd_proc),
            hInstance: hinst.into(),
            hIcon: icon.unwrap_or_default(),
            hCursor: LoadCursorW(None, IDC_ARROW).unwrap_or_default(),
            lpszClassName: class_name,
            ..Default::default()
        };
        RegisterClassExW(&wc);

        let title_w: Vec<u16> = title_str.encode_utf16().chain(std::iter::once(0)).collect();
        let style = WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | WS_CLIPCHILDREN;

        let init_h = (*state_ptr).desired_height_dip();
        let mut rc = RECT {
            left: 0,
            top: 0,
            right: WIN_WIDTH_DIP as i32,
            bottom: init_h as i32,
        };
        let _ = AdjustWindowRectExForDpi(&mut rc, style, false, Default::default(), 96);
        let win_w = rc.right - rc.left;
        let win_h = rc.bottom - rc.top;
        let sx = GetSystemMetrics(SM_CXSCREEN);
        let sy = GetSystemMetrics(SM_CYSCREEN);
        let x = ((sx - win_w) / 2).max(0);
        let y = ((sy - win_h) / 2).max(0);

        let hwnd = CreateWindowExW(
            Default::default(),
            class_name,
            PCWSTR(title_w.as_ptr()),
            style,
            x,
            y,
            win_w,
            win_h,
            None,
            None,
            Some(hinst.into()),
            Some(state_ptr as *const _),
        )?;

        let state_ref = &mut *state_ptr;
        state_ref.hwnd = hwnd;
        let actual_dpi = GetDpiForWindow(hwnd);
        if actual_dpi > 0 {
            state_ref.dpi = actual_dpi as f32;
        }
        state_ref.apply_dwm();
        // Re-center accurately for monitor DPI.
        let w_px = (WIN_WIDTH_DIP * state_ref.dpi / 96.0).round() as i32;
        let h_px = (state_ref.desired_height_dip() * state_ref.dpi / 96.0).round() as i32;
        let mut drc = RECT {
            left: 0,
            top: 0,
            right: w_px,
            bottom: h_px,
        };
        let _ = AdjustWindowRectExForDpi(
            &mut drc,
            style,
            false,
            Default::default(),
            state_ref.dpi as u32,
        );
        let fw = drc.right - drc.left;
        let fh = drc.bottom - drc.top;
        let fx = ((sx - fw) / 2).max(0);
        let fy = ((sy - fh) / 2).max(0);
        let _ = SetWindowPos(hwnd, None, fx, fy, fw, fh, SWP_NOZORDER);

        state_ref.gfx = Gfx::new().ok();

        let _ = ShowWindow(hwnd, SW_SHOW);

        let mut msg = MSG::default();
        while GetMessageW(&mut msg, None, 0, 0).as_bool() {
            let _ = TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        drop(Box::from_raw(state_ptr));
        CoUninitialize();
    }

    // Keep COLORREF import active on all configs.
    let _ = COLORREF(0);
    Ok(())
}

unsafe extern "system" fn wnd_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    if msg == WM_NCCREATE {
        unsafe {
            let cs = &*(lparam.0 as *const windows::Win32::UI::WindowsAndMessaging::CREATESTRUCTW);
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, cs.lpCreateParams as isize);
            return DefWindowProcW(hwnd, msg, wparam, lparam);
        }
    }

    let ptr = unsafe { GetWindowLongPtrW(hwnd, GWLP_USERDATA) } as *mut AppState;
    if ptr.is_null() {
        return unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) };
    }
    let state = unsafe { &mut *ptr };

    match msg {
        WM_CREATE => LRESULT(0),
        WM_ERASEBKGND => LRESULT(1),
        WM_PAINT => {
            let mut ps = PAINTSTRUCT::default();
            unsafe {
                let _ = BeginPaint(hwnd, &mut ps);
            }
            state.paint();
            unsafe {
                let _ = EndPaint(hwnd, &ps);
            }
            LRESULT(0)
        }
        WM_SIZE => {
            let width = (lparam.0 & 0xFFFF) as u32;
            let height = ((lparam.0 >> 16) & 0xFFFF) as u32;
            if let Some(gfx) = state.gfx.as_mut() {
                gfx.resize(width, height, state.dpi);
            }
            state.invalidate();
            LRESULT(0)
        }
        WM_DPICHANGED => {
            let new_dpi = (wparam.0 & 0xFFFF) as f32;
            if new_dpi > 0.0 {
                state.dpi = new_dpi;
            }
            let suggested = unsafe { &*(lparam.0 as *const RECT) };
            unsafe {
                let _ = SetWindowPos(
                    hwnd,
                    None,
                    suggested.left,
                    suggested.top,
                    suggested.right - suggested.left,
                    suggested.bottom - suggested.top,
                    SWP_NOZORDER | SWP_NOACTIVATE,
                );
            }
            state.invalidate();
            LRESULT(0)
        }
        WM_SETTINGCHANGE => {
            let now_dark = is_system_dark_mode();
            if now_dark != state.dark {
                state.dark = now_dark;
                state.apply_dwm();
                state.invalidate();
            }
            LRESULT(0)
        }
        WM_MOUSEMOVE => {
            if !state.tracking_mouse {
                let mut tme = TRACKMOUSEEVENT {
                    cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32,
                    dwFlags: TME_LEAVE,
                    hwndTrack: hwnd,
                    dwHoverTime: 0,
                };
                unsafe {
                    let _ = TrackMouseEvent(&mut tme);
                }
                state.tracking_mouse = true;
            }
            let pt = mouse_dip(lparam, state.dpi);
            let hit = state.hit_test(pt.x as f32, pt.y as f32);
            if hit != state.hovered {
                state.hovered = hit;
                state.invalidate();
            }
            LRESULT(0)
        }
        WM_MOUSELEAVE => {
            state.tracking_mouse = false;
            if state.hovered.is_some() {
                state.hovered = None;
                state.invalidate();
            }
            LRESULT(0)
        }
        WM_SETCURSOR => {
            if (lparam.0 & 0xFFFF) as u32 == 1 {
                // HTCLIENT
                let id = if state.hovered.is_some() {
                    IDC_HAND
                } else {
                    IDC_ARROW
                };
                unsafe {
                    if let Ok(cur) = LoadCursorW(None, id) {
                        SetCursor(Some(cur));
                    }
                }
                return LRESULT(1);
            }
            unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
        }
        WM_LBUTTONDOWN => {
            let pt = mouse_dip(lparam, state.dpi);
            let hit = state.hit_test(pt.x as f32, pt.y as f32);
            if hit.is_some() {
                state.pressed = hit;
                unsafe {
                    SetCapture(hwnd);
                }
                state.invalidate();
            }
            LRESULT(0)
        }
        WM_LBUTTONUP => {
            let pt = mouse_dip(lparam, state.dpi);
            let hit = state.hit_test(pt.x as f32, pt.y as f32);
            let was = state.pressed.take();
            unsafe {
                let _ = ReleaseCapture();
            }
            state.invalidate();
            if let (Some(p), Some(h)) = (was, hit) {
                if p == h {
                    state.on_click(p);
                }
            }
            LRESULT(0)
        }
        WM_KEYDOWN => {
            let vk = wparam.0 as u16;
            if vk == VK_RETURN.0 {
                state.start_primary_action();
                return LRESULT(0);
            }
            if vk == VK_ESCAPE.0 && !matches!(state.stage, Stage::Working { .. }) {
                unsafe {
                    let _ = DestroyWindow(hwnd);
                }
                return LRESULT(0);
            }
            unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) }
        }
        WM_PROGRESS => {
            state.drain_progress();
            LRESULT(0)
        }
        WM_CLOSE => {
            if matches!(state.stage, Stage::Working { .. }) {
                // Prevent closing mid-extraction to avoid half-installed files.
                return LRESULT(0);
            }
            unsafe {
                let _ = DestroyWindow(hwnd);
            }
            LRESULT(0)
        }
        WM_DESTROY => {
            if let Some(gfx) = state.gfx.as_mut() {
                gfx.drop_target();
            }
            unsafe {
                PostQuitMessage(0);
            }
            LRESULT(0)
        }
        _ => unsafe { DefWindowProcW(hwnd, msg, wparam, lparam) },
    }
}

fn mouse_dip(lparam: LPARAM, dpi: f32) -> POINT {
    let x_px = (lparam.0 & 0xFFFF) as i16 as f32;
    let y_px = ((lparam.0 >> 16) & 0xFFFF) as i16 as f32;
    POINT {
        x: (x_px * 96.0 / dpi) as i32,
        y: (y_px * 96.0 / dpi) as i32,
    }
}
