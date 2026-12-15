namespace AIPhotoManagerPro.Services
{
    public class WatermarkOptions
    {
        public string WatermarkText { get; set; } = "© STUDIO PROOF - ANH XEM THU";
        public string? LogoImagePath { get; set; }
        public int PositionMode { get; set; } = 4; // 0=BR, 1=BL, 2=Center, 3=DiagonalSingle, 4=DiagonalTiledGrid
        public int OpacityPercent { get; set; } = 55;
        public int ScalePercent { get; set; } = 100; // 50..200
        public int TextColorMode { get; set; } = 0; // 0=White, 1=Gold, 2=Black, 3=Silver
        public bool StampFileName { get; set; } = true;
        public int MaxDimension { get; set; } = 1920; // 0 = Original
        public long JpegQuality { get; set; } = 88;
        public bool KeepOriginalFileName { get; set; } = true;
        public bool IncludeRawWithoutJpg { get; set; } = true;
        public string OutputFolder { get; set; } = "";
    }
}
