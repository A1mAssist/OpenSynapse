using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

// Coordinates are in the full 300 x 340 product image, not a key's inset hit rectangle.
// Null anchors mean the factory view has numbered badges and labels, without leader lines.
// LabelOrder is zero-based within the LabelOnLeft column.
internal sealed record NagaMappingGeometry(
    string? Outline, double? AnchorX, double? AnchorY, bool? LabelOnLeft, int LabelOrder);

internal static class RazerNagaMappingGeometry
{
    internal static NagaMappingGeometry? Resolve(ushort productId, string viewId, byte buttonId)
    {
        var keys = (RazerProductAliases.Canonical(productId), viewId) switch
        {
            (0x0067 or 0x0093 or 0x008F, "top") => TrinityTop,
            (0x008D, "top") => LeftHandedTop,
            (0x0096, "top") => XTop,
            (0x00A7, "top") => V2ProTop,
            (0x00B4, "top") => V2HyperSpeedTop,
            (0x0067 or 0x0093 or 0x008F or 0x00A7, "side2") => TwoButtonSide,
            (0x0067 or 0x0093, "side7") => TrinitySide7,
            (0x008F or 0x00A7, "side6") => ProSide6,
            (0x0067 or 0x0093 or 0x008F or 0x0096 or 0x00A7, "side12") => TrinitySide12,
            (0x008D, "side12") => LeftHandedSide12,
            (0x00B4, "side12") => V2HyperSpeedSide12,
            _ => null,
        };
        return keys is not null && keys.TryGetValue(buttonId, out var geometry) ? geometry : null;
    }

    // Sources: factory bundles 103/141/143/147/150/167/180, groupList + drawLine/drawRightLine.
    // The 310px canvas starts 5px left of the 300px image; with dotRadius=2.5 its
    // (x + 3r, y + r) endpoints become (x + 2.5, y + 2.5) in image coordinates.
    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> TrinityTop =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x02] = new(null, 183.5, 61.5, false, 0),
            [0x09] = new(null, 150.5, 81.5, false, 1),
            [0x35] = new(null, 166.5, 101.5, false, 2),
            [0x0A] = new(null, 150.5, 123.5, false, 3),
            [0x0B] = new(null, 150.5, 139.5, false, 4),
            [0x0C] = new(null, 150.5, 159.5, false, 5),
            [0x01] = new(null, 116.5, 59.5, true, 0),
            [0x03] = new(null, 150.5, 101.5, true, 1),
            [0x34] = new(null, 134.5, 101.5, true, 2),
        };

    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> LeftHandedTop =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x02] = new(null, 124.5, 60.5, true, 0),
            [0x09] = new(null, 150.5, 81.5, true, 1),
            [0x35] = new(null, 133.5, 102.5, true, 2),
            [0x0A] = new(null, 150.5, 123.5, true, 3),
            [0x0B] = new(null, 150.5, 139.5, true, 4),
            [0x0C] = new(null, 150.5, 159.5, true, 5),
            [0x01] = new(null, 182.5, 62.5, false, 0),
            [0x03] = new(null, 150.5, 102.5, false, 1),
            [0x34] = new(null, 166.5, 102.5, false, 2),
        };

    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> XTop =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x02] = new(null, 183.5, 61.5, false, 0),
            [0x09] = new(null, 150.5, 81.5, false, 1),
            [0x0A] = new(null, 150.5, 123.5, false, 2),
            [0x60] = new(null, 150.5, 144.5, false, 3),
            [0x01] = new(null, 116.5, 59.5, true, 0),
            [0x03] = new(null, 150.5, 101.5, true, 1),
        };

    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> V2ProTop =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x02] = new(null, 183.5, 61.5, false, 0),
            [0x09] = new(null, 150.5, 81.5, false, 1),
            [0x35] = new(null, 166.5, 101.5, false, 2),
            [0x0A] = new(null, 150.5, 123.5, false, 3),
            [0x01] = new(null, 116.5, 59.5, true, 0),
            [0x03] = new(null, 150.5, 101.5, true, 1),
            [0x34] = new(null, 134.5, 101.5, true, 2),
            [0x6D] = new(null, 150.5, 144.5, true, 3),
            [0x60] = new(null, 150.5, 162.5, true, 4),
        };

    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> V2HyperSpeedTop =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x01] = new(null, 116.5, 59.5, true, 0),
            [0x0B] = new(null, 89.5, 77.5, true, 1),
            [0x0C] = new(null, 89.5, 102.5, true, 2),
            [0x34] = new(null, 130.5, 105.5, true, 3),
            [0x02] = new(null, 183.5, 61.5, false, 0),
            [0x09] = new(null, 150.5, 81.5, false, 1),
            [0x03] = new(null, 150.5, 97.5, false, 2),
            [0x35] = new(null, 166.5, 107.5, false, 3),
            [0x0A] = new(null, 150.5, 122.5, false, 4),
        };

    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> TwoButtonSide =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x05] = new(null, 180.5, 157.5, false, 0),
            [0x04] = new(null, 182.5, 187.5, false, 1),
        };

    // Source SVG viewBox is 0 0 300 340. CSS left:50% + translateX(-50%) places
    // its viewport exactly over config-img (width:300px); the net path transform is identity.
    // Paths below are baked into absolute M/L/C/Z coordinates, including the distinct
    // left-handed and 00B4 shapes. ProSide6's old half-size rectangles are inset hit
    // targets, not a factory SVG scale: never fit these full outlines to those rectangles.
    // drawCircleButton/render supply the side/order; these plates do not draw leader lines.
    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> TrinitySide7 =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x50] = new("M167,144.9 L163.4,156.9 C162.3,156.7 161.1,156.6 160,156.6 C156,156.6 152.4,157.9 149.3,160 L140,150.5 C145.4,146.4 152.1,144 159.4,144 C162,144 164.6,144.3 167,144.9 Z", null, null, false, 0),
            [0x51] = new("M166,157 L169.5,145 C177.5,147.5 183.1,153.2 187,160.6 L177.3,167 C175.1,162.2 171,158.5 166,157 Z", null, null, false, 1),
            [0x52] = new("M191,177.7 C191,182.4 190,187 188.2,191 L178,184.7 C178.9,182.4 179.4,179.9 179.4,177.2 C179.4,174.8 179,172.6 178.3,170.5 L188.1,164 C190,168.2 191,172.8 191,177.7 Z", null, null, false, 2),
            [0x53] = new("M147,161.8 C143.2,165.2 140.8,170.3 140.5,176 L127,176 C127.4,166.4 131.6,157.8 138,152 L147,161.8 Z", null, null, true, 0),
            [0x54] = new("M147,192.1 L138.1,202 C131.4,196 127.2,188 127,178 L140.6,178 C140.9,183.6 143.3,188.7 147,192.1 Z", null, null, true, 1),
            [0x55] = new("M163.3,197 L167,209.2 C164.6,209.8 162,210.1 159.4,210.1 C152.1,210.1 145.4,207.8 140,204 L149.1,194.1 C152.2,196.2 155.9,197.4 159.9,197.4 C161.1,197.3 162.2,197.2 163.3,197 Z", null, null, true, 2),
            [0x56] = new("M176.9,187 L187,193.2 C183.2,200.7 177.5,206.4 169.6,209 L166,196.2 C170.7,194.8 174.6,191.4 176.9,187 Z", null, null, true, 3),
        };

    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> TrinitySide12 =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x40] = new("M147,146 L149,160.3 L134.9,163.9 C133.5,164.3 132.1,163.4 131.7,162 L131,153.4 C130.8,151.3 132.2,149.5 134.1,149 L147,146 Z", null, null, true, 0),
            [0x41] = new("M164.2,142 L166,156.2 L150.7,160 L149,145.6 Z", null, null, true, 1),
            [0x42] = new("M180.9,152.5 L167.7,155.9 L165.9,141.6 L176.6,139.1 C178.5,138.6 179.2,139.1 179.9,141 L182.8,149.1 C183.3,150.6 182.4,152.1 180.9,152.5 Z", null, null, true, 2),
            [0x43] = new("M149.5,166 L151,178.4 L137.3,181.9 C135.5,182.4 133.7,181.1 133.5,179.2 L133,172.9 C132.9,171.3 134,169.8 135.6,169.4 L149.5,166 Z", null, null, true, 3),
            [0x44] = new("M166,162 L167.5,174.2 L152.4,178 L151,165.7 L151,165.7 Z", null, null, true, 4),
            [0x45] = new("M184.7,169.9 L169.5,174 L168.1,161.5 L183.1,158 C184.1,157.7 185.1,158.4 185.3,159.4 L187,165.8 C187.3,167.6 186.3,169.4 184.7,169.9 Z", null, null, true, 5),
            [0x46] = new("M151.5,183 L153,195.5 L139.1,198.8 C137.4,199.2 135.7,198 135.5,196.3 L135,189.7 C134.9,188.1 135.9,186.7 137.5,186.3 L151.5,183 Z", null, null, false, 0),
            [0x47] = new("M168.5,179 L170,191.4 L154.5,195 L153,182.6 Z", null, null, false, 1),
            [0x48] = new("M189,184 C189,185.6 187.9,187 186.4,187.4 L171.5,191 L170,178.7 L185.1,175.1 C186.8,174.7 188.8,175.7 188.9,177.4 C189,179 189,184 189,184 Z", null, null, false, 2),
            [0x49] = new("M153.5,200 L155,212.4 L140.9,215.9 C139,216.4 137,215 137,213.1 L136.9,206.1 C136.9,204.7 137.9,203.4 139.4,203.1 L153.5,200 Z", null, null, false, 3),
            [0x4A] = new("M170.5,196 L172,208.1 L156.5,212 L155,199.5 Z", null, null, false, 4),
            [0x4B] = new("M189,194.6 L188.1,201.6 C188.1,203 187.2,204.3 185.8,204.6 L173.5,207.9 L172,195.4 L185.9,192 C187.5,191.7 189,192.9 189,194.6 Z", null, null, false, 5),
        };

    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> LeftHandedSide12 =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x40] = new("M121.9,152.4 C126.5,154.1 131.4,155.7 136.4,157.2 L134.6,174.9 C128,172.9 122,170.9 117.8,169 C115.6,168 114.5,165.4 115.2,163.1 C116.3,159.9 117.5,156.4 118.5,153.9 C119.1,152.6 120.6,151.9 121.9,152.4 Z", null, null, true, 0),
            [0x41] = new("M157.2,162.8 L154.7,180.4 C148.9,178.9 142.6,177.3 136.6,175.5 L138.4,157.8 C144.9,159.8 151.4,161.5 157.2,162.8 Z", null, null, true, 1),
            [0x42] = new("M177.3,170.4 C177,173.8 176.7,177.4 176.4,180.2 C176.1,183 173.4,184.9 170.7,184.3 C167.2,183.5 162.2,182.3 156.6,181 L159.1,163.4 C165.5,164.9 170.9,166 174.3,166.6 C176.2,166.9 177.5,168.5 177.3,170.4 Z", null, null, true, 2),
            [0x43] = new("M116.7,172.3 C121.7,174.6 127.8,176.9 134.2,179 L132.5,193.8 C125.8,191.6 119.3,189.2 113.8,186.7 C111.8,185.8 110.7,183.7 111,181.6 C111.3,179.3 111.8,176.7 112.4,174.4 C112.8,172.5 114.9,171.5 116.7,172.3 Z", null, null, true, 3),
            [0x44] = new("M154.1,184.6 L151.7,199.5 C146.2,198 140.3,196.3 134.4,194.4 L136.1,179.6 C142.2,181.5 148.4,183.2 154.1,184.6 Z", null, null, true, 4),
            [0x45] = new("M174.7,192.3 C174.4,195 174.1,197.8 173.8,200.2 C173.5,202.6 171.3,204.2 168.9,203.7 C164.8,202.9 159.5,201.6 153.6,200.1 L156,185.2 C162.3,186.7 167.8,187.8 171.7,188.5 C173.6,188.7 174.9,190.4 174.7,192.3 Z", null, null, true, 5),
            [0x46] = new("M132,197.5 L129.9,212.3 C123.9,210.2 117.8,207.8 112.2,205.1 C110.3,204.2 109.1,202.3 109.2,200.2 C109.3,197.9 109.4,195.2 109.5,192.8 C109.6,190.8 111.7,189.5 113.5,190.3 C119.2,192.9 125.5,195.3 132,197.5 Z", null, null, false, 0),
            [0x47] = new("M133.9,198.1 C139.9,200 145.8,201.8 151.2,203.2 L149.6,218.3 C144.1,216.8 138,215 131.9,212.9 L133.9,198.1 Z", null, null, false, 1),
            [0x48] = new("M172.1,212.1 C171.9,214.1 171.7,216.6 171.5,218.9 C171.2,221.3 169,222.9 166.7,222.4 C163,221.7 157.7,220.5 151.5,218.9 L153.2,203.8 C159.9,205.6 165.5,206.9 168.9,207.6 C170.9,208 172.3,210 172.1,212.1 Z", null, null, false, 2),
            [0x49] = new("M113.4,209.2 C119.4,211.9 124.6,214 129.4,215.9 L127.6,230.2 C122.4,228.4 117.5,226.4 113.5,224.4 C111.4,223.3 110.1,221.2 110,218.9 C109.9,216.5 109.7,214.1 109.7,212 C109.5,209.8 111.5,208.4 113.4,209.2 Z", null, null, false, 3),
            [0x4A] = new("M149,222.2 L147,235.9 C141.4,234.4 135.3,232.7 129.5,230.7 L131.3,216.5 C138.2,219.1 143.9,220.9 149,222.2 Z", null, null, false, 4),
            [0x4B] = new("M169.5,229.5 C169.4,231.8 169.1,234.5 168.8,236.6 C168.5,238.9 166.3,240.5 164,240 C160.5,239.2 155.1,238 148.9,236.4 L150.9,222.7 C156.7,224.2 161.7,225 166.6,225.9 C168.4,226.3 169.6,227.8 169.5,229.5 Z", null, null, false, 5),
        };

    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> ProSide6 =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x50] = new("M187.6,163.4 C187.5,163 187.4,162.6 187.4,162.1 C186.9,159.7 186.3,157.3 185.5,154.9 C185.1,153.7 184.7,152.5 184.3,151.3 C184.1,150.7 183.8,150.1 183.6,149.4 L183.2,148.4 L183,147.9 L182.7,147.2 C180.1,140.2 171.9,137.6 164.7,140.8 C164.6,140.8 164.6,140.9 164.5,140.9 C167.2,145.5 171.6,154.1 174.1,165.4 C179.4,164.6 184.7,163.8 187.6,163.4 Z", null, null, false, 0),
            [0x51] = new("M175.8,175.5 C176.3,180.6 176.4,185.3 176.2,189.5 L189.8,189.9 C189.9,185.2 189.7,180.7 189.4,176.4 C189.1,172.1 188.4,167.7 187.6,163.4 C184.7,163.8 179.4,164.6 174.1,165.4 C174.8,168.5 175.4,171.9 175.8,175.5 Z", null, null, false, 1),
            [0x52] = new("M176.2,189.5 C175.6,202.5 172.4,211.2 170.6,215.2 C170.9,215.3 171.3,215.4 171.6,215.5 C176.4,216.7 181.4,215.5 184.6,212.3 C186.2,210.7 187.2,208.3 187.8,206 C189.2,200.6 189.7,195.5 189.9,190.6 C189.9,190.4 189.9,190.2 189.9,190 L176.2,189.5 Z", null, null, false, 2),
            [0x55] = new("M164.5,140.9 C157.7,144 154.6,151.6 157.9,158.4 L157.9,158.3 C157.9,158.3 157.9,158.3 157.9,158.3 L157.9,158.4 L158,158.6 L158.2,159.1 C158.3,159.4 158.5,159.8 158.6,160.2 C158.9,160.9 159.1,161.8 159.4,162.6 C159.9,164.1 160.3,165.8 160.7,167.4 C163.7,167 169,166.2 174.3,165.5 C171.5,154.1 167.1,145.4 164.5,140.9 Z", null, null, true, 0),
            [0x54] = new("M175.8,175.5 C175.4,171.9 174.8,168.5 174.1,165.4 C168.8,166.2 163.5,166.9 160.5,167.3 C160.5,167.5 160.6,167.6 160.6,167.8 C161.4,171.3 162.2,175 162.5,178.7 C162.8,182.3 163,185.8 163,189.1 L176.2,189.5 C176.4,185.3 176.3,180.6 175.8,175.5 Z", null, null, true, 1),
            [0x53] = new("M163,189.1 C163,189.4 163,189.6 163,189.9 C162.9,193.4 162.6,196.8 162,199.6 L162,199.8 C161.5,202.1 161.5,205.1 162.1,207.2 C163.3,211.2 166.4,214 170.6,215.3 C172.5,211.3 175.7,202.6 176.2,189.6 L163,189.1 Z", null, null, true, 2),
        };

    private static readonly IReadOnlyDictionary<byte, NagaMappingGeometry> V2HyperSpeedSide12 =
        new Dictionary<byte, NagaMappingGeometry>
        {
            [0x40] = new("M143.88,135.39 L145.99,150.48 L131.11,154.28 C129.63,154.7 128.16,153.75 127.73,152.28 L127,143.2 C126.79,140.98 128.27,139.09 130.27,138.56 L143.88,135.39 Z", null, null, true, 0),
            [0x41] = new("M162.03,131.17 L163.93,146.15 L147.79,150.16 L146,134.97 L162.03,131.17 Z", null, null, true, 1),
            [0x42] = new("M179.65,142.25 L165.72,145.84 L163.82,130.75 L175.11,128.11 C177.11,127.58 177.85,128.11 178.59,130.11 L181.65,138.66 C182.18,140.24 181.23,141.83 179.65,142.25 Z", null, null, true, 2),
            [0x43] = new("M146.52,157.49 L148.1,170.57 L133.65,174.26 C131.75,174.79 129.85,173.42 129.64,171.41 L129.11,164.76 C129,163.07 130.17,161.49 131.85,161.07 L146.52,157.49 Z", null, null, true, 3),
            [0x44] = new("M163.93,153.27 L165.51,166.14 L149.58,170.15 L148.1,157.17 L148.1,157.17 L163.93,153.27 Z", null, null, true, 4),
            [0x45] = new("M183.66,161.6 L167.62,165.93 L166.14,152.74 L181.97,149.05 C183.03,148.73 184.08,149.47 184.29,150.53 L186.08,157.28 C186.4,159.18 185.34,161.08 183.66,161.6 Z", null, null, true, 5),
            [0x46] = new("M148.63,176.43 L150.21,189.62 L135.55,193.1 C133.76,193.52 131.96,192.26 131.75,190.46 L131.22,183.5 C131.11,181.81 132.17,180.33 133.86,179.91 L148.63,176.43 Z", null, null, false, 0),
            [0x47] = new("M166.56,172.21 L168.14,185.29 L151.79,189.09 L150.21,176 L166.56,172.21 Z", null, null, false, 1),
            [0x48] = new("M188.19,177.48 C188.19,179.17 187.03,180.65 185.45,181.07 L169.73,184.87 L168.15,171.89 L184.08,168.09 C185.87,167.67 187.98,168.72 188.09,170.52 C188.19,172.21 188.19,177.48 188.19,177.48 Z", null, null, false, 2),
            [0x49] = new("M150.74,194.36 L152.32,207.44 L137.44,211.13 C135.44,211.66 133.33,210.18 133.33,208.18 L133.22,200.79 C133.22,199.31 134.28,197.94 135.86,197.62 L150.74,194.36 Z", null, null, false, 3),
            [0x4A] = new("M168.67,190.14 L170.25,202.91 L153.9,207.02 L152.32,193.83 L168.67,190.14 Z", null, null, false, 4),
            [0x4B] = new("M188.19,188.66 L187.24,196.05 C187.24,197.53 186.29,198.9 184.81,199.22 L171.83,202.7 L170.25,189.51 L184.91,185.92 C186.61,185.6 188.19,186.87 188.19,188.66 Z", null, null, false, 5),
        };
}
