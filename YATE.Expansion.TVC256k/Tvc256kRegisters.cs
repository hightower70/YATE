namespace YATE.Expansion.TVC256k;

/// <summary>
/// TVC256k++ register addresses, as in firmware v0.25. The rest of the 256 registers read 0 and ignore writes.
/// </summary>
internal static class Tvc256kRegisters
{
    // Memory paging (milestone M1)
    public const byte REG_MEMORY_P2 = 0xB0;
    public const byte REG_MEMORY_P3 = 0xB1;
    public const byte REG_MEMORY_MAP_8M_P2_LOW = 0xB2;
    public const byte REG_MEMORY_MAP_8M_P2_HIGH = 0xB3;
    public const byte REG_MEMORY_MAP_8M_P3_LOW = 0xB4;
    public const byte REG_MEMORY_MAP_8M_P3_HIGH = 0xB5;
    public const byte REG_MEMORY_PSRAM_SIZE_IN_MB = 0xB6;
    public const byte REG_MEMORY_ROM_PAGE = 0xB7;

    // Function execute (milestone M2 file functions / later graphics)
    public const byte REG_FUNCTION_EXECUTE = 0xC0;
    public const byte REG_FUNCTION_PARAM_START = 0xC1;
    public const byte REG_FUNCTION_RESULT = 0xC2;
    public const byte REG_FUNCTION_MULTI_EXECUTE = 0xC6; // chained function calls; read returns 0xFF when done
    public const byte REG_FUNCTION_BITMAP_BASE = 0xC7; // graphics draw target: 0xFF=displayed bitmap, else n*0x8000

    // Firmware version (read-only)
    public const byte REG_FW_VERSION_MAJOR = 0xC3;
    public const byte REG_FW_VERSION_MINOR = 0xC4;

    public const byte REG_DRIVE_SELECT = 0xC5;
    public const byte REG_DRIVE_PSRAM_VALID = 0xC8;
    public const byte REG_DRIVE_FLASH_VALID = 0xC9;
    public const byte REG_DRIVE_DSK_VALID = 0xCA;

    // USB / file system (milestone M2)
    public const byte REG_USB_DETECTED = 0xD0; // doc: REG_USB_INIT
    public const byte REG_USB_MSC_CMD = 0xD6;
    public const byte REG_USB_DEBUG = 0xDC; // plain storage

    // USB mouse (milestone M3). DX/DY are signed deltas accumulated since the last read.
    public const byte REG_USB_MOUSE_BUTTONS = 0xD1;
    public const byte REG_USB_MOUSE_DX = 0xD2;
    public const byte REG_USB_MOUSE_DY = 0xD3;
    public const byte REG_USB_MOUSE_DW = 0xD4;
    public const byte REG_USB_MOUSE_SPEED = 0xD5;

    // Graphics overlay sprite registers (milestone M5). 16 sprites.
    public const byte REG_SPRITE_X = 0x00;              // $00-$1F: 16-bit LE X per sprite
    public const byte REG_SPRITE_Y = 0x20;              // $20-$3F: 16-bit LE Y per sprite
    public const byte REG_SPRITE_COLOR = 0x40;          // $40-$4F: 2-colour sprite colour (IRGB)
    public const byte REG_SPRITE_PHASE = 0x50;          // $50-$5F: sprite image/phase index
    public const byte REG_SPRITE_FOREGROUND = 0x60;     // $60-$6F: per-sprite foreground byte view
    public const byte REG_SPRITE_ENABLE = 0x70;         // $70-$7F: per-sprite enable byte view
    public const byte REG_SPRITE_COLORMODE = 0x80;      // $80-$8F: per-sprite colourmode byte view
    public const byte REG_SPRITE_ENABLE_LOW = 0x90;
    public const byte REG_SPRITE_ENABLE_HIGH = 0x91;
    public const byte REG_SPRITE_FOREGROUND_LOW = 0x92;
    public const byte REG_SPRITE_FOREGROUND_HIGH = 0x93;
    public const byte REG_SPRITE_COLORMODE_LOW = 0x94;
    public const byte REG_SPRITE_COLORMODE_HIGH = 0x95;
    public const byte REG_SPRITE_SP_COLLISION_LOW = 0x96;
    public const byte REG_SPRITE_SP_COLLISION_HIGH = 0x97;
    public const byte REG_SPRITE_BG_COLLISION_LOW = 0x98;
    public const byte REG_SPRITE_BG_COLLISION_HIGH = 0x99;
    public const byte REG_SPRITE_SP_IRQMASK_LOW = 0x9A;
    public const byte REG_SPRITE_SP_IRQMASK_HIGH = 0x9B;
    public const byte REG_SPRITE_BG_IRQMASK_LOW = 0x9C;
    public const byte REG_SPRITE_BG_IRQMASK_HIGH = 0x9D;
    public const byte REG_SPRITE_BASE_ADDR = 0x9E;      // low 3 bits << 14 (=*0x4000)

    // Graphics overlay screen registers (milestone M5).
    public const byte REG_SCREEN_VIDEOMODE = 0xA0; // 0=none, 1=2-colour text, 2=16-colour text, 3=bitmap
    public const byte REG_SCREEN_SCREEN_BASE_ADDR = 0xA1;
    public const byte REG_SCREEN_SCREEN_COLOR_BASE_ADDR = 0xA2;
    public const byte REG_SCREEN_FONT_BASE_ADDR = 0xA3;
    public const byte REG_SCREEN_BITMAP_BASE_ADDR = 0xA4; // low 2 bits << 15 (=*0x8000)
    public const byte REG_SCREEN_SCROLL_X = 0xA5;         // low 3 bits = pixel scroll; bit7 = wide side border
    public const byte REG_SCREEN_SCROLL_Y = 0xA6;         // low 3 bits = pixel scroll; bit7 = wide top/bottom border
    public const byte REG_SCREEN_BORDER_COLOR = 0xA7;     // low 4 bits IRGB, wide-border colour; TVC port $00 writes it too
    public const byte REG_SCREEN_Y = 0xA8;                // read-only raster line counter (21..255,0..)
    public const byte REG_SCREEN_MAX_Y = 0xA9;            // height of the picture: 2..239, 240 after power-on

    // vSID sound (milestone M4): 32 registers at $E0..$FF map to SID registers 0..31.
    public const byte REG_SID_BASE = 0xE0;
    public const int SidRegisterCount = 32;
}

