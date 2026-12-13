using System;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIRoom.Core;

namespace AIRoom.Shell.Editor;

public sealed partial class SceneViewport
{
    // These editing aids are used only when the selected subtree has no readable mesh.
    // The whole stand-in picks, hides, focuses and moves as one authored instance.
    private void AddProxy(SceneInstance item, Transform3D parent)
    {
        string key = (item.Node ?? item.Id ?? "").ToLowerInvariant();
        key = key[(key.LastIndexOf('/') + 1)..];
        bool Is(string kind) => key.Contains(kind, StringComparison.Ordinal);

        const int ink = 0x253143, frame = 0x465467, cream = 0xD6D8CD, wood = 0xB28663;
        const int timber = 0x775B4A, blue = 0x6584A0, cushion = 0x536D82, brass = 0xCFA171;
        int count = 0;
        void Part(double x, double y, double z, double w, double h, double d, int rgb, double tilt = 0)
        {
            var color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            var matrix = Matrix3D.Identity;
            matrix.Scale(new Vector3D(w, h, d));
            if (tilt != 0) matrix.Rotate(new Quaternion(new Vector3D(0, 0, 1), tilt));
            matrix.Translate(new Vector3D(x, y, z));
            matrix.Append(parent.Value);
            AddGeometry(_world, UnitBox, new MatrixTransform3D(matrix), OverrideColor(item, color), item, false);
            count++;
        }
        void Legs(double x, double z, double h, double width = .06)
        {
            foreach (int side in new[] { -1, 1 })
                foreach (int end in new[] { -1, 1 })
                    Part(side * x, h / 2, end * z, width, h, width, ink);
        }

        bool floor = false;
        if (item.Role == SceneInstanceRoles.RoomShell || key == "roomshell" || key == "room_shell")
        {
            Part(2, -.04, 1.8, 5.8, .08, 4.6, 0x786357);
            Part(2, 1.5, -.2, 5.8, 3, .12, 0x536275);
            Part(-.92, 1.5, 1.8, .12, 3, 4.6, 0x465265);
            Part(2, .065, -.12, 5.8, .13, .045, 0x333E52);
            Part(-.84, .065, 1.8, .045, .13, 4.6, 0x333E52);
        }
        else if (item.Role == SceneInstanceRoles.Floor)
            Part(0, -.025, 0, 1, .05, 1, 0x81766C);
        else if (Is("chair"))
        {
            floor = true;
            Part(0, .45, 0, .54, .10, .5, cushion);
            Part(0, .72, -.23, .5, .47, .085, frame);
            Part(0, .245, 0, .065, .35, .065, ink);
            Part(0, .065, 0, .58, .055, .06, ink);
            Part(0, .065, 0, .06, .055, .58, ink);
            foreach (var side in new[] { -1, 1 })
            {
                Part(.27 * side, .535, 0, .035, .19, .035, ink);
                Part(.27 * side, .63, 0, .055, .035, .32, frame);
            }
        }
        else if (Is("computer") || Is("deskpc") || Is("monitor"))
        {
            Part(0, .015, 0, .32, .03, .17, frame);
            Part(0, .09, 0, .05, .14, .05, ink);
            Part(0, .295, 0, .72, .39, .049, ink);
            Part(0, .3, .025, .68, .34, .005, 0x6EA7BF);
        }
        else if (Is("lamp"))
        {
            floor = Is("floor");
            double height = floor ? 1.68 : .56;
            Part(0, .015, 0, .24, .03, .24, frame);
            Part(0, height / 2, 0, .026, height - .05, .026, brass);
            double size = floor ? .38 : .18;
            Part(0, height - size / 3, 0, size, size * .65, size, 0xF4CE93);
            Part(0, height - size * .66, 0, size * .94, .02, size * .94, 0xFFF3C4);
        }
        else if (Is("cup") || Is("mug"))
        {
            Part(0, .07, 0, .105, .14, .105, 0xBF7652);
            Part(0, .14, 0, .088, .004, .088, Is("empty") ? timber : 0x79B8CF);
            if (Is("pen"))
            {
                Part(-.02, .16, 0, .012, .13, .012, ink, 12);
                Part(.022, .16, 0, .012, .16, .012, brass, -9);
            }
            else Part(.066, .079, 0, .039, .065, .018, cream);
        }
        else if (Is("bookshelf"))
        {
            floor = true;
            Part(0, 1, -.19, 1.5, 2, .025, timber);
            foreach (var side in new[] { -1, 1 })
                Part(.73 * side, 1, 0, .04, 2, .4, wood);
            foreach (var height in new[] { .07, .35, .62, 1.15, 1.6, 2 })
                Part(0, height - .02, 0, 1.5, .04, .4, wood);
        }
        else if (Is("book"))
        {
            Part(0, .11, 0, .08, .22, .16, 0x91504B);
            Part(0, .16, .082, .064, .012, .004, cream);
        }
        else if (Is("plant"))
        {
            floor = !Is("small");
            double u = floor ? 1 : .46;
            Part(0, .205 * u, 0, .41 * u, .41 * u, .41 * u, 0xC28C69);
            Part(0, .4 * u, 0, .46 * u, .07 * u, .46 * u, wood);
            Part(0, .74 * u, 0, .035 * u, .64 * u, .035 * u, 0x416256);
            for (int i = -2; i <= 2; i++)
                Part(.125 * i * u, (1.05 - .15 * Math.Abs(i)) * u, i % 2 * .12 * u, .16 * u,
                    (.84 - Math.Abs(i) * .11) * u, .23 * u, i % 2 == 0 ? 0x538973 : 0x7FAD86, -25 * i);
        }
        else if (Is("sofa"))
        {
            floor = true;
            Legs(.99, .34, .16, .09);
            Part(0, .225, 0, 2.4, .21, .95, frame);
            Part(0, .58, -.38, 2.4, .52, .19, cushion);
            foreach (int side in new[] { -1, 1 })
            {
                Part(1.105 * side, .47, 0, .19, .31, .94, cushion);
                Part(.505 * side, .405, .09, .995, .16, .75, blue);
                Part(.505 * side, .65, -.23, .995, .37, .14, blue);
            }
        }
        else if (Is("window"))
        {
            Part(0, 0, 0, 1.86, 1.38, .08, ink);
            Part(0, 0, .043, 1.75, 1.27, .01, 0x91C7E5);
            Part(0, 0, .05, .045, 1.34, .04, frame);
            Part(0, .29, .05, 1.84, .044, .04, frame);
            Part(0, -.69, .025, 1.97, .067, .21, cream);
        }
        else if (Is("curtain"))
        {
            for (int i = -2; i <= 2; i++)
                Part(i * .079, 0, i % 2 == 0 ? .025 : 0, .082, 2.38, .068, i % 2 == 0 ? 0x7389A1 : 0x60748A);
        }
        else if (Is("rug"))
        {
            Part(0, 0, 0, 1.38, .012, 1.05, 0x76958D);
            Part(0, .006, 0, 1.3, .006, .97, 0x486662);
        }
        else if (Is("piano") || Is("keyboardinstrument"))
        {
            floor = true;
            foreach (var side in new[] { -1, 1 })
                Part(.59 * side, .34, 0, .05, .68, .34, frame);
            Part(0, .68, 0, 1.4, .11, .45, ink);
            Part(0, .74, -.08, 1.3, .03, .22, cream);
            for (int i = 0; i < 28; i++)
                if (i % 7 != 2 && i % 7 != 6)
                    Part((i - 13) * .046, .769, -.03, .027, .03, .13, ink);
        }
        else if (Is("bench"))
        {
            floor = true;
            Legs(.43, .16, .39);
            Part(0, .42, 0, 1.03, .1, .42, timber);
        }
        else if (Is("picture"))
        {
            Part(0, 0, 0, .6, .8, .045, wood);
            Part(0, 0, .025, .55, .75, .01, cream);
            Part(0, 0, .033, .44, .64, .008, 0x4B7986);
        }
        else if (Is("desk") || Is("table"))
        {
            floor = true;
            Legs(.79, .355, .7, .055);
            Part(0, .71, 0, 1.8, .08, .9, wood);
            Part(0, .632, -.34, 1.58, .08, .04, timber);
        }
        else
        {
            bool centered = Is("camerarig");
            var (w, h, d, color) = key switch
            {
                "pckeyboard" => (.45, .035, .16, ink),
                "mouse" => (.08, .035, .12, frame),
                "headphones" => (.2, .09, .12, ink),
                "tray" => (.4, .03, .26, timber),
                "cushion" => (.45, .4, .2, 0xD29A78),
                "sheetmusic" => (.4, .02, .3, cream),
                "camerarig" => (.16, .11, .13, 0x62C9CD),
                _ => (.5, .5, .5, 0x6D7B91)
            };
            Part(0, centered ? 0 : h / 2, 0, w, h, d, color);
        }
        _proxyCount += count;
        if (floor && _bounds.TryGetValue(item, out var bounds) && VisibleInShot(item)) AddContactShadow(bounds);
    }
}
