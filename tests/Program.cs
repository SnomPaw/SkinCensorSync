// Runs the parts of the plugin that need no game. From the folder of the repository: dotnet run --project tests
using Newtonsoft.Json.Linq;
using SkinCensorSync;

var bad = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    if (!ok)
        bad++;
}

// The layer in a model. This one is made up: a level of detail with skin, cloth, skin and hair, and one that two levels share.
{
    var skins = new HashSet<string> { "bibo" };
    foreach (var (version, shared) in ((uint, bool)[])[(0x01000005, false), (0x01000006, true)])
    {
        var before = FakeModel.Make(version, shared);
        var after = SkinLayer.Add(before, skins, false).Data;
        Check(FakeModel.Read(after, 0) == "bibo,top_a,bibo,bibopube,censorlayer,censorlayer" && FakeModel.Read(after, 1) == "top_a,bibo,censorlayer", $"the layers go behind the meshes of their level ({version:X})");
        Check(FakeModel.Read(after, 2) == (shared ? FakeModel.Read(after, 1) : string.Empty), "levels that use the same meshes still do");
        Check(after.AsSpan(after.Length - FakeModel.DataSize).SequenceEqual(before.AsSpan(before.Length - FakeModel.DataSize)), "the corners and triangles stay as they are");
        Check(BitConverter.ToUInt32(after, 16) - BitConverter.ToUInt32(before, 16) == after.Length - before.Length, "and the file knows where they are now");
        // The first table has the hips in the second place, the other one does not have them.
        var lined = SkinLayer.Add(before, skins);
        Check(lined.Bone == 3 && FakeModel.Read(lined.Data, 0) == "bibo,top_a,bibo,bibopube,censorlayer3,censorlayer3" && FakeModel.Read(lined.Data, 1) == "top_a,bibo,censorlayer3", "one material is enough, since the hips are in one place");
        Check(FakeModel.Bones(before) == "a,j_kosi,b|b,a,b" && FakeModel.Bones(lined.Data) == "a,j_kosi,b,j_kosi|b,a,b,j_kosi", "in every table: " + FakeModel.Bones(lined.Data));
        var none = FakeModel.Make(version, shared, "j_kao");
        var added = SkinLayer.Add(none, skins);
        Check(added.Bone == 3 && FakeModel.Bones(added.Data) == "a,j_kao,b,j_kosi|b,a,b,j_kosi", "also when the model does not know them at all: " + FakeModel.Bones(added.Data));
        Check(BitConverter.ToUInt32(added.Data, 16) - BitConverter.ToUInt32(none, 16) == added.Data.Length - none.Length, "the file knows where the corners are then, too");
        Check(Refused(() => SkinLayer.Add(after, skins)).Contains("already"), "never two layers");

        // A face is covered whole. The names are as long as those of a body, so they can be changed in the file.
        var face = System.Text.Encoding.Latin1.GetBytes(System.Text.Encoding.Latin1.GetString(before).Replace("b0001_", "f0001_"));
        var whole = SkinLayer.Add(face, null);
        Check(FakeModel.Read(whole.Data, 0) == "bibo,top_a,bibo,bibopube" + string.Concat(Enumerable.Repeat(",censorlayer3", 4)), "every mesh of a face gets a layer, with one material");
        Check(Refused(() => SkinLayer.Add(before, new HashSet<string> { "b" })).Contains("no skin"), "a model without that skin is refused");
        Check(Refused(() => SkinLayer.Add(before[..300], skins)).Length > 0, "half a file is refused");
    }

    Check(SkinLayer.NameNextTo("/mt_c0201b0001_bibo.mtrl", null) == "/mt_c0201b0001_censorlayer.mtrl" && SkinLayer.NameNextTo("mt_c0201b0001_bibo.mtrl", 7) == "mt_c0201b0001_censorlayer7.mtrl" && SkinLayer.IsLayer("mt_c0201b0001_censorlayer7.mtrl") && SkinLayer.KindOf("mt_c0201e0001_top_a.mtrl") is null, "names");
    var material = CensorMaterial.Make(new CensorStyle(CensorKind.Blur, 12, 25));
    var texture = CensorMaterial.Texture4();
    Check(texture.Length == 80 + (4 * (16 + 4 + 1)) && BitConverter.ToUInt32(texture, 28) == 80 && BitConverter.ToUInt32(texture, 36) == texture.Length - 4, "the empty texture");
    Check(CensorMaterial.NewSignal() is { Length: < 70 } name && name.EndsWith(".tex") && name != CensorMaterial.NewSignal(), "a new name: " + CensorMaterial.NewSignal());
    Check(material.Length == 2408 && BitConverter.ToUInt16(material, 4) == 2408 && Fits(material) && !Fits(new byte[5000]), "the material");
}

// Latex, and a face as a mask.
{
    var signal = CensorMaterial.NewSignal();
    byte[] Latex(float shine, int color = 0xFF0000) => CensorMaterial.MakeLatex(new CensorStyle(CensorKind.Latex, 0, 0, color, false, shine), signal);
    float[] Row(byte[] material) => [.. Enumerable.Range(0, 32).Select(i => (float)BitConverter.ToHalf(material, 16 + 20 + BitConverter.ToUInt16(material, 8) + 4 + (2 * i)))];
    var (matte, shiny) = (Row(Latex(0)), Row(Latex(1)));
    Check(matte is [1, 0, 0, _, 0, 0, 0, ..] && matte[16] == 1 && matte[21] == 0, "without shine it is matte");
    Check(shiny is [1, 0, 0, _, 1, 1, 1, ..] && shiny[16] is > 0.09f and < 0.11f && shiny[21] == 1, "and with it, it is not");
    Check(BitConverter.ToUInt16(Latex(1), 4) == Latex(1).Length && Latex(1).AsSpan().IndexOf("character.shpk"u8) > 0 && Latex(1).AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(signal)) > 0 && !Fits(Latex(1)), "the material");
    Check(CensorMaterial.Texture4(0x11223344)[80..84].SequenceEqual(new byte[] { 0x44, 0x33, 0x22, 0x11 }) && CensorMaterial.IsSignal(signal) && !CensorMaterial.IsSignal(CensorMaterial.LatexMask), "the textures");

    // For a face it starts from the skin of the game. This one is made up, but it is written the same way.
    var plain = CensorMaterial.Write(["a_norm.tex", "b_mask.tex", "c_base.tex"], "skin.shpk", 0, [], [(0x380CAED0, 0x2BDB45F1)], [(0x29AC0223, [0.5f]), (0x2C2A34DD, [1, 1, 1]), (0xB5545FBB, [2])],
        [(0x0C5EC1F1, 1), (0x8A4E82B6, 2), (0x115306BE, 3)], 5);
    var face = FaceLatex.Make(plain, new CensorStyle(CensorKind.Latex, 0, 0, 0xFF8000, true, 1), signal);
    var names = System.Text.Encoding.ASCII.GetString(face, 16 + 20, BitConverter.ToUInt16(face, 8)).Split('\0');
    Check(names[..3].SequenceEqual([FaceLatex.Normal, FaceLatex.ShineOf(signal), FaceLatex.White]) && names[^2..].Contains("") && names.Contains("skin.shpk") && BitConverter.ToUInt16(face, 4) == face.Length, "the skin of a face gets other textures");
    float[] last = [.. Enumerable.Range(0, 3).Select(i => BitConverter.ToSingle(face, face.Length - 12 + (4 * i)))];
    Check(last is [1, > 0.45f and < 0.48f, 0] && BitConverter.ToSingle(face, face.Length - 20) == 0.5f && BitConverter.ToSingle(face, face.Length - 16) == 2, "and the color, and keeps the rest");
    Check(face.Length - plain.Length == names.Take(6).Sum(n => n.Length + 1) + (4 - (names.Take(6).Sum(n => n.Length + 1) % 4)) % 4 - BitConverter.ToUInt16(plain, 8), "nothing else is longer");
    Check(FaceLatex.Shine(0) == 0xFFFFFFFF && FaceLatex.Shine(1) == 0xFFFF1AFF && CensorMaterial.IsSignal(FaceLatex.ShineOf(signal)), "the shine");
    Check(Refused(() => FaceLatex.Make(Latex(1), new CensorStyle(CensorKind.Latex, 0, 0), signal)).Length > 0 && Refused(() => FaceLatex.Make(plain[..90], new CensorStyle(CensorKind.Latex, 0, 0), signal)).Length > 0, "another material is refused");

    var head = FakeHead.Make();
    var mask = FaceMask.Make(head);
    var (skin, room) = (FakeHead.Read(mask, 0), FakeHead.Read(mask, 2));
    Check(FakeHead.Read(head, 0).Groove > 0.015f && room.Groove < 0.004f, $"the mouth is closed: {FakeHead.Read(head, 0).Groove:0.0000} before, {room.Groove:0.0000} after");
    Check(room.Material == "/mt_c0801f0001_censorlayer.mtrl" && skin.Material == room.Material && FakeHead.Read(mask, 1).Material == room.Material, "the skin and the mask are latex, and the collar too");
    Check(room.Triangles == 2 * 72 * 64 && skin.Triangles == FakeHead.Read(head, 0).Triangles, "the mask has the place of something else");
    Check(FakeHead.Read(head, 0).Bones == "j_f_dago,j_kao" && skin.Bones == "j_kao" && room.Bones == "j_kao", "only the head moves it");
    // The neck is open below, with 180 edges all around. Nothing of the eyes is left: what is there now is only that collar.
    var (collar, low) = (FakeHead.Read(mask, 1), FakeHead.Places(mask, 1));
    Check(collar.Triangles == 4 * 180 && collar.Out && collar.Bones == "j_kao" && low.All(p => p.Y is > 1.3605f and < 1.3661f), $"the neck gets a collar: {collar}");
    Check(low.Count(p => p.Y > 1.36599f && FakeHead.Places(head, 0).Contains(p)) >= 180 && low.Where(p => p.Y < 1.3655f).All(p => new System.Numerics.Vector2(p.X, p.Z).Length() < 0.0495f), "it starts at the edge and goes down inside of the body");
    Check(room.Out && FakeHead.Read(FaceMask.Make(FakeHead.Make(inside: true)), 2).Out == false, "it faces the same way as the skin");
    Check(room.Least > 0, "it is never inside the face");
    Check(Refused(() => FaceMask.Make(mask)).Contains("already"), "never twice");
    Check(Refused(() => FaceMask.Make(FakeHead.Make(eyes: "etc_a"))).Contains("names") && Refused(() => FaceMask.Make(FakeHead.Make(room: 25))).Contains("room"), "a face without what it needs is refused");
    Check(Refused(() => FaceMask.Make(FakeModel.Make(0x01000006, false))).Length > 0, "a body too");

    // The game's own faces have more in them, and no room for a mask.
    var small = FakeHead.Make(room: 25);
    var (own, like) = (FakeHead.OfTheGame(small, false), FakeHead.OfTheGame(small, true));
    Check(ModelFile.Nearest(own).SequenceEqual(like), "a face of the game becomes like a modded one, and nothing else changes in it");
    var ofGame = FaceMask.Make(own);
    var (gameSkin, gameRoom) = (FakeHead.Read(ofGame, 0), FakeHead.Read(ofGame, 2));
    Check(gameRoom.Triangles == 2 * 72 * 64 && gameRoom.Groove < 0.004f && gameRoom.Least > 0 && gameRoom.Out && gameRoom.Bones == "j_kao", $"it gets a whole mask: {gameRoom}");
    Check(gameSkin.Triangles == FakeHead.Read(small, 0).Triangles && gameSkin.Bones == "j_kao" && FakeHead.Read(ofGame, 1).Triangles == 4 * 180 && gameSkin.Material == gameRoom.Material, "and the rest is like on others");
    Check(SkinLayer.Add(own, null).Data.SequenceEqual(SkinLayer.Add(like, null).Data) && FakeModel.Read(SkinLayer.Add(like, null, false).Data, 0) == "fac_a,iri_a,fac_b,censorlayer,censorlayer,censorlayer", "blocks, blur and color go over it too");
    var strange = own.ToArray();
    strange[28]++;
    Check(Refused(() => FaceMask.Make(strange)).Contains("order") && Refused(() => SkinLayer.Add(strange, null)).Contains("order"), "one that is put together in another way is refused");
}

// The color. The checksums were compared with those in all 94 programs of the real shader, and these are what came out for made up data.
{
    byte[] Count(int length) => [.. Enumerable.Range(0, length).Select(i => (byte)i)];
    Check(Convert.ToHexString(ColorShader.Checksum(Count(100))) == "FAEB9B05484202EFB555F0DBE2BC5829" && Convert.ToHexString(ColorShader.Checksum(Count(140))) == "1AF769CF11FAE9BD858941B9CA0C1808", "the checksum of a program, with a short and a long end");
    var shader = FakeModel.Shader();
    var colored = ColorShader.Make(shader);
    Check(colored.Length == shader.Length && Fits(colored) && FakeModel.Programs(colored).All(p => p.Good), "a colored shader has the same size, and its programs are valid");
    Check(FakeModel.Programs(colored).Select(p => p.Settings).SequenceEqual([20u, 16u]) && FakeModel.Programs(colored)[1].Program.SequenceEqual(FakeModel.Programs(shader)[1].Program), "only the program with the black is changed");
    Check(Refused(() => ColorShader.Make(colored)).Length > 0 && Refused(() => ColorShader.Make(new byte[5000])).Length > 0, "another shader is refused");
    shader[^1]++;
    Check(ColorShader.Make(shader).Length > 0, "what has no black does not matter");

    float[] Colors(int color) => [.. ColorShader.Settings.Select(id => FakeModel.Setting(CensorMaterial.Make(new CensorStyle(CensorKind.Color, 20, 4, color)), id))];
    Check(Colors(0xFF0080) is [1, 0, > 0.215f and < 0.217f, 1], "the color in the material");
    Check(CensorMaterial.Make(new CensorStyle(CensorKind.Color, 20, 4)).Length == 2408 && new CensorStyle(CensorKind.Blur, 20, 4, 5) is { NeedsColor: false }, "black and the others need nothing new");
}

// Putting it on, with a pretended game.
{
    var game = new FakeGame();
    var told = new List<string>();
    var now = 0L;
    var cover = new CensorCover(game, told.Add, () => now);
    var style = new CensorStyle(CensorKind.Blocks3D, 20, 1.5f);

    // Something goes wrong while the files are made.
    game.Own = () => throw new InvalidOperationException("Broken.");
    Press();
    Check(cover is { On: false, Failed: true } && cover.Said.Contains("Broken") && game.Redraws == 0, "without the changed shader nothing happens");
    game.Own = FakeModel.Shader;

    Press();
    Check(cover is { On: true, Failed: false, Busy: false } && game.Redraws == 1 && game.On!.Count == 4, "on, with one redraw: " + cover.Said);
    Check(game.On!.ContainsKey(FakeGame.Material("censorlayer3")) && game.On.Values.All(File.Exists), "the material is next to the skin");
    Check((File.GetAttributes(game.Folder()) & FileAttributes.Hidden) != 0 || !OperatingSystem.IsWindows(), "hidden from Penumbra's list of mods");
    var first = game.On[FakeGame.Top];
    var signal = game.On.Keys.Single(k => k.Contains("/face/"));
    Check(File.ReadAllBytes(game.On[FakeGame.Material("censorlayer3")]).AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(signal + "\0")) > 0, "the layer brings something of the face along");

    Press();
    Check(cover.On && game.On[FakeGame.Top] == first, "a second time starts from the original and not from the layer");
    Check(!game.On.ContainsKey(signal) && game.On.Keys.Count(k => k.Contains("/face/")) == 1, "with a new name each time, so others redraw you again");
    var black = game.On[CensorMaterial.Shader];

    game.Own = () => throw new InvalidOperationException("Broken.");
    cover.Cover(style with { Kind = CensorKind.Color, Color = 0xFF0000 });
    Wait();
    Check(cover is { On: true, Failed: true } && cover.Said.Contains("Broken") && cover.Style == style, "when the color cannot be made, the layer from before stays");
    game.Own = FakeModel.Shader;
    cover.Cover(style with { Kind = CensorKind.Color, Color = 0xFF0000 });
    Wait();
    Check(cover is { On: true, Failed: false, Style.Color: 0xFF0000 }, "and then it works");
    Check(game.On[CensorMaterial.Shader] != black, "the colored shader is put on with the layer");
    Press();
    Check(cover.Style == style && game.On[CensorMaterial.Shader] == black, "and is gone again with another look");

    game.Wear = [FakeGame.Worn(FakeGame.Legs, "Legs")];
    game.Files[FakeGame.Legs] = FakeModel.Make(0x01000006, false);
    Press();
    Check(cover.On && game.On.ContainsKey(FakeGame.Top) && game.On.ContainsKey(FakeGame.Legs), "what was worn before stays covered");

    game.Wear = [FakeGame.Worn(FakeGame.Legs, "Legs"), FakeGame.Worn("chara/x_sho.mdl", "Feet"), FakeGame.Worn("chara/x_glv.mdl", "Hands") with { Problem = "odd" }];
    Press();
    Check(cover is { On: true, Failed: true } && cover.Said.Contains("Feet: its file was not found") && cover.Said.Contains("Hands: odd"), "it says what is not covered");

    var on = game.On;
    game.Own = () => throw new InvalidOperationException("Broken.");
    Press();
    Check(cover is { On: true, Failed: true } && game.On == on, "when it fails, the layer from before stays on");
    Check(game.Gaps == 0, "and it was never off for a frame");

    game.NotNow = "Not in group pose.";
    cover.Off();
    Check(cover.On && cover.Said == "Not in group pose.", "not in group pose");
    game.NotNow = null;
    cover.Off();
    Check(!cover.On && game.On is null, "off again");

    game.Own = FakeModel.Shader;
    Press();
    cover.Cover(style);
    cover.Close();
    cover.Tick();
    Check(!cover.On && game.On is null, "closing takes it off, also while it works");
    Check(told.All(t => !t.Contains(Path.GetTempPath()) && !t.Contains(".mdl")), "no folders in the log");

    void Press()
    {
        cover.Cover(style);
        Wait();
    }

    void Wait()
    {
        for (var i = 0; i < 2000 && cover.Busy; i++)
        {
            Thread.Sleep(1);
            game.Frame();
            cover.Tick();
        }
    }
}

// It looks after itself until it is taken off.
{
    var game = new FakeGame { Files = { ["chara/x_dwn.mdl"] = FakeModel.Make(0x01000006, false), ["chara/x_fac.mdl"] = FakeModel.Make(0x01000006, false) } };
    var now = 0L;
    var log = new List<string>();
    var cover = new CensorCover(game, log.Add, () => now);
    var style = new CensorStyle(CensorKind.Blocks3D, 20, 1.5f);

    Run(5000);
    Check(!cover.On && game.Redraws == 0, "nothing by itself before it was wanted");
    cover.Cover(style);
    Run(20000);
    Check(cover is { On: true, Wanted: true } && game.Redraws == 1 && cover.TakeNews() is null, "no redraw again when everything is fine");

    game.Wear = [FakeGame.Worn(FakeGame.Top, "Body"), FakeGame.Worn(FakeGame.Legs, "Legs")];
    Run(5000);
    Check(game.On!.ContainsKey(FakeGame.Legs) && game.Redraws == 2 && Covered(), "new clothes are covered, with one redraw");
    game.Wear = [FakeGame.Worn(FakeGame.Top, "Body")];
    Run(5000);
    game.Wear = [FakeGame.Worn(FakeGame.Top, "Body"), FakeGame.Worn(FakeGame.Legs, "Legs")];
    Run(5000);
    Check(game.Redraws == 2 && Covered(), "clothes from before are covered at once, without one");

    game.Redraw();
    Run(5000);
    Check(game.Redraws == 3 && Covered(), "a redraw by somebody else changes nothing");
    game.Changed = true;
    Run(5000);
    Check(game.Redraws == 3, "nor does a setting that has nothing to do with it");
    var before = game.On![FakeGame.Top];
    game.Files[FakeGame.Top] = FakeModel.Make(0x01000006, true);
    game.Swapped[FakeGame.Top] = "other_top.mdl";
    game.Files["other_top.mdl"] = game.Files[FakeGame.Top];
    game.Changed = true;
    Run(5000);
    Check(game.Redraws == 4 && game.On![FakeGame.Top] != before && Covered(), "another model from a mod is taken over");

    game.Whose = new(9, 2, 3, new byte[8]);
    Run(5000);
    Check(game.Redraws == 5, "another collection");
    game.On = null;
    game.Redraw();
    Run(5000);
    Check(game.On is not null && Covered() && game.Redraws == 7, "Penumbra was loaded again");

    game.Wear = [.. game.Wear, FakeGame.Worn("chara/x_sho.mdl", "Feet"), FakeGame.Worn("chara/x_fac.mdl", "Face") with { IsFace = true }];
    Run(60000);
    Check(game.Redraws == 8 && cover.TakeNews() is { } news && news.Contains("Feet") && !news.Contains("Face"), "what cannot be covered is said, once, and not tried for ever");
    Run(60000);
    Check(cover.TakeNews() is null && game.Redraws == 8, "and then it is quiet");
    game.Wear = [.. game.Wear.Where(w => w.Part != "Feet")];
    cover.Cover(style with { Face = true });
    Run(5000);
    Check(game.On!.ContainsKey("chara/x_fac.mdl") && Covered() && cover.TakeNews() is null, "the face when it is wanted");
    cover.Cover(style);
    Run(5000);
    Check(!game.On!.ContainsKey("chara/x_fac.mdl") && cover.TakeNews() is null, "and not when it is not");

    game.NeverLoads = "chara/x_glv.mdl";
    var redraws = game.Redraws;
    game.Wear = [FakeGame.Worn(FakeGame.Top, "Body"), FakeGame.Worn("chara/x_glv.mdl", "Hands")];
    game.Files["chara/x_glv.mdl"] = FakeModel.Make(0x01000006, false);
    Run(120000);
    Check(game.Redraws - redraws == 2 && cover.TakeNews() is not null, "when it does not help it ends after two redraws");
    game.NeverLoads = null;

    cover.Off();
    redraws = game.Redraws;
    Run(20000);
    Check(cover is { On: false, Wanted: false } && game.Redraws == redraws && game.On is null, "off stays off");

    // The game was closed with it on, and it cannot be made at first.
    game.Own = () => throw new InvalidOperationException("Broken.");
    cover = new CensorCover(game, log.Add, () => now);
    cover.Keep(style);
    Run(60000);
    Check(!cover.On && game.Redraws == redraws && cover.TakeNews() is { } missing && missing.StartsWith("Your skin is not covered."), "it says when it cannot be put on again");
    game.Own = FakeModel.Shader;
    game.Changed = true;
    Run(5000);
    Check(cover.On && Covered(), "and is put on when it can be");
    game.NotNow = "Not in group pose.";
    game.Wear = [FakeGame.Worn("chara/y_top.mdl", "Body")];
    redraws = game.Redraws;
    Run(20000);
    Check(game.Redraws == redraws, "never in group pose");

    bool Covered() => ((ICoverGame)game).Worn()!.All(w => w.Covered);

    void Run(int ms)
    {
        for (var end = now + ms; now < end; now += 50)
        {
            cover.Tick();
            for (var i = 0; i < 2000 && cover.Making; i++)
                Thread.Sleep(1);
        }
    }
}

// No bare moment: the skin itself has a stand-in, and what has a layer finds the real one under another name.
{
    string bibo = FakeGame.Material("bibo"), real = FakeGame.Material("censorskin_bibo");
    var renamed = SkinLayer.WithRealSkin(FakeModel.Make(0x01000006, false), new HashSet<string> { "bibo", "a" });
    Check(FakeModel.Read(renamed, 0) == "censorskin_bibo,top_a,censorskin_bibo,bibopube" && FakeModel.Read(renamed, 1) == "top_a,censorskin_bibo", "the skin in a model gets the other name, and nothing else does");
    var other = FakeModel.Make(0x01000006, false);
    Check(SkinLayer.WithRealSkin(other, new HashSet<string> { "a" }) == other && SkinLayer.UsualNameOf(SkinLayer.RealNameOf("/mt_c0201b0001_bibo.mtrl")) == "/mt_c0201b0001_bibo.mtrl" && !SkinLayer.IsLayer(SkinLayer.RealNameOf("mt_c0201b0001_a.mtrl")), "one without that skin stays, and the name leads back");

    var body = FakeBody.Make();
    var game = new FakeGame { Files = { [bibo] = [1, 2, 3], [FakeGame.Material("a")] = [4, 5, 6], ["chara/x_dwn.mdl"] = FakeModel.Make(0x01000006, false), ["chara/x_top.mdl"] = body, ["chara/x_glv.mdl"] = FakeBody.Make(false, 1.1f), ["chara/x_sho.mdl"] = [1, 2, 3] } };
    var now = 0L;
    var cover = new CensorCover(game, _ => { }, () => now);
    var style = new CensorStyle(CensorKind.Color, 0, 1.5f, 0xFF8000, StandIn: true);
    cover.Cover(style);
    Run(5000);
    var on = game.On!;
    var plain = File.ReadAllBytes(on[bibo]);
    Check(cover is { On: true, Failed: false } && on[bibo].EndsWith(WornSkin.PlainEnding) && on[FakeGame.Material("a")] == on[bibo] && !on.ContainsKey(FakeGame.Material("b")), "every skin that there is has the stand-in: " + cover.Said);
    Check(plain.AsSpan().IndexOf("character.shpk"u8) > 0 && plain.SequenceEqual(CensorMaterial.MakePlain(style)) && plain.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(CensorMaterial.PlainRow + "\0")) > 0 && on.ContainsKey(CensorMaterial.PlainRow), "in the color of the layer");
    Check(File.ReadAllBytes(on[real]).SequenceEqual(new byte[] { 1, 2, 3 }) && FakeBody.Read(File.ReadAllBytes(on[FakeGame.Top]), 0, 1).Material.Contains("censorskin_bibo") && FakeBody.Read(File.ReadAllBytes(on[FakeGame.Top]), 0, 2).Material.Contains("censorlayer"), "and what is covered has the real one below its layer");
    game.Bare = 0;
    game.Wear = [game.Wear[0], FakeGame.Worn(FakeGame.Legs, "Legs")];
    Check(((ICoverGame)game).Worn()![1] is { Covered: false, Plain: true }, "new clothes are in one color at once");
    Run(5000);
    Check(((ICoverGame)game).Worn()!.All(w => w.Covered) && game is { Redraws: 2, Bare: 0, Gaps: 0 }, "then they get their layer, and were never bare");
    game.Wear = [game.Wear[0], FakeGame.Worn("chara/x_sho.mdl", "Feet")];
    Run(60000);
    Check(((ICoverGame)game).Worn()![1].Plain && cover.TakeNews() is { } news && news.Contains("Only in one color: Feet") && !news.Contains("Not covered") && game.Bare == 0, "what cannot be covered stays like that, and it is said");

    // Only the chest: gloves have nothing to cover, so they get the real skin.
    game.Wear = [game.Wear[0]];
    cover.Cover(style with { Parts = BodyParts.Chest });
    Run(5000);
    var redraws = game.Redraws;
    game.Wear = [game.Wear[0], FakeGame.Worn("chara/x_glv.mdl", "Hands")];
    Run(5000);
    Check(game.Redraws == redraws + 1 && cover.HasNone("chara/x_glv.mdl") && ((ICoverGame)game).Worn()![1] is { Covered: false, Plain: false } && cover.TakeNews() is null, "what has none of the parts shows the real skin");
    Check(FakeBody.Read(File.ReadAllBytes(game.On!["chara/x_glv.mdl"]), 0, 1).Material.Contains("censorskin_bibo"), "from its own file");
    game.Files["other.mtrl"] = [7, 8, 9];
    game.Swapped[bibo] = "other.mtrl";
    game.Changed = true;
    Run(5000);
    Check(File.ReadAllBytes(game.On![real]).SequenceEqual(new byte[] { 7, 8, 9 }), "another skin from a mod is taken over");
    cover.Cover(style with { StandIn = false });
    Run(5000);
    Check(!game.On!.ContainsKey(bibo) && !game.On.ContainsKey(real) && ((ICoverGame)game).Worn()![0].Covered, "without it everything is as before");

    // How that looks in Penumbra's tree.
    static JObject Node(string path, string file, params JObject[] children) => new() { ["GamePath"] = path, ["ActualPath"] = file, ["Children"] = new JArray(children) };
    var ours = $@"C:\mods\{WornSkin.FolderName}\";
    var glass = Node(CensorMaterial.Shader, ours + "x.shpk");
    var skin = Node("shader/sm5/shpk/skin.shpk", "shader/sm5/shpk/skin.shpk");
    var tree = new JObject { ["Nodes"] = new JArray(
        Node("chara/a_top.mdl", ours + "1.mdl", Node(real, @"C:\mods\body\skin.mtrl", skin), Node(FakeGame.Material("censorlayer3"), ours + "2.mtrl", glass), Node(FakeGame.Material("a"), ours + "3.plain.mtrl")),
        Node("chara/a_dwn.mdl", @"C:\mods\x.mdl", Node(bibo, ours + "3.plain.mtrl")),
        Node("chara/a_glv.mdl", ours + "4.mdl", Node(FakeGame.Material("censorskin_a"), ours + "5.mtrl", skin)),
        Node("chara/a_sho.mdl", @"C:\mods\y.mdl", Node(bibo, ours + "6.mtrl"))) };
    var seen = WornSkin.Read(tree);
    Check(seen.Select(w => (w.Covered, w.Plain)).SequenceEqual([(true, false), (false, true), (false, false), (true, false)]), "a layer, the stand-in, the real skin and latex are told apart: " + string.Join(", ", seen.Select(w => $"{w.Covered} {w.Plain}")));
    Check(seen[0].Skins.SequenceEqual([bibo, FakeGame.Material("a")]) && seen[2].Skins.SequenceEqual([FakeGame.Material("a")]) && seen.All(w => w.Problem is null), "and all go by their usual names");

    void Run(int ms)
    {
        for (var end = now + ms; now < end; now += 50)
        {
            cover.Tick();
            game.Frame();
            for (var i = 0; i < 2000 && cover.Making; i++)
                Thread.Sleep(1);
        }
    }
}

// The shader comes with the plugin, and no mod is needed.
{
    var game = new FakeGame();
    var style = new CensorStyle(CensorKind.Blocks3D, 20, 1.5f);
    var cover = new CensorCover(game, _ => { }, () => 0);
    Press(style);
    Check(cover is { On: true, Failed: false } && File.ReadAllBytes(game.On![CensorMaterial.Shader]).SequenceEqual(game.Shader()), "its own shader is put on with the layer: " + cover.Said);
    Press(style with { Kind = CensorKind.Color, Color = 0xFF });
    Check(cover is { On: true, Failed: false } && !File.ReadAllBytes(game.On![CensorMaterial.Shader]).SequenceEqual(game.Shader()), "in a color too");
    // A mod with one that can censor too. If it is turned off, nothing of the layer may go with it.
    game.Glass = game.Other;
    game.Files[game.Other] = [.. FakeModel.Shader(), 1];
    Press(style);
    Check(cover.On && File.ReadAllBytes(game.On![CensorMaterial.Shader]).SequenceEqual(game.Shader()), "also when a mod has one");
    game.Glass = CensorMaterial.Shader;
    Check(game.Resolve(CensorMaterial.Shader) == game.On![CensorMaterial.Shader], "so it stays when that mod is turned off");
    cover.Off();
    Check(game.On is null, "and it is gone with the layer");

    // The real one, wherever the tests are started.
    var up = new DirectoryInfo(AppContext.BaseDirectory);
    while (up is not null && !File.Exists(Path.Combine(up.FullName, "SkinCensorSync.slnx")))
        up = up.Parent;
    var real = File.ReadAllBytes(Path.Combine(up!.FullName, "SkinCensorSync", "Data", "characterglass.shpk"));
    Check(Fits(real) && ColorShader.Make(real).Length == real.Length, "the one that comes with the plugin can censor, and in color");

    void Press(CensorStyle how)
    {
        cover.Cover(how);
        for (var i = 0; i < 2000 && cover.Busy; i++)
        {
            Thread.Sleep(1);
            cover.Tick();
        }
    }
}

// Latex is on the skin itself, so clothes with the same skin need nothing.
{
    var game = new FakeGame { Files =
        {
            ["chara/x_fac.mdl"] = FakeHead.Make(),
            [FaceLatex.Plain] = CensorMaterial.Write(["a", "b", "c"], "skin.shpk", 0, [], [], [], [(0x0C5EC1F1, 1), (0x8A4E82B6, 2), (0x115306BE, 3)], 5)
        }
    };
    game.Files.Remove(FakeGame.Top);
    game.Wear = [FakeGame.Worn(FakeGame.Top, "Body") with { Problem = "some of its skin has a material of its own", Own = ["chara/x_skin.mtrl"] }];
    var now = 0L;
    var cover = new CensorCover(game, _ => { }, () => now);
    var latex = new CensorStyle(CensorKind.Latex, 0, 0, 0x102030, false, 0.8f);
    Wait(latex);
    Check(cover is { On: true, Failed: false } && game.On!.ContainsKey(FakeGame.Material("bibo")) && game.On.ContainsKey("chara/x_skin.mtrl"), "latex needs no other mod, and takes skin with a material of its own too: " + cover.Said);
    Check(!game.On!.Keys.Any(k => k.EndsWith(".mdl")) && !game.On.ContainsKey(CensorMaterial.Shader), "no model is changed");
    var redraws = game.Redraws;
    game.Wear = [FakeGame.Worn(FakeGame.Legs, "Legs")];
    for (; now < 20000; now += 50)
        cover.Tick();
    Check(game.Redraws == redraws && cover.TakeNews() is null, "new clothes with the same skin are latex at once");

    game.Wear = [FakeGame.Worn(FakeGame.Legs, "Legs"), new WornModel("Face", "chara/x_fac.mdl", ["chara/human/c0801/obj/face/f0001/material/mt_c0801f0001_fac_a.mtrl"], false, null, true)];
    Wait(latex with { Face = true });
    Check(cover is { On: true, Failed: false } && game.On!.ContainsKey("chara/x_fac.mdl") && game.On.ContainsKey("chara/human/c0801/obj/face/f0001/material/mt_c0801f0001_censorlayer.mtrl") && File.ReadAllBytes(game.On["chara/human/c0801/obj/face/f0001/material/mt_c0801f0001_censorlayer.mtrl"]).AsSpan().IndexOf("skin.shpk"u8) > 0, "the face gets the mask, with a material of its own: " + cover.Said);
    string face = "chara/human/c0801/obj/face/f0001/material/mt_c0801f0001_censorlayer.mtrl", body = FakeGame.Material("bibo");
    Check(File.ReadAllBytes(game.On![body]).AsSpan().IndexOf("character.shpk"u8) > 0, "the body has its own latex");
    Wait(latex with { Face = true, Same = true });
    Check(cover is { On: true, Failed: false } && game.On![body] == game.On[face] && game.On["chara/x_skin.mtrl"] == game.On[face], "or that of the face, everywhere");

    void Wait(CensorStyle style)
    {
        cover.Cover(style);
        for (var i = 0; i < 5000 && cover.Busy; i++)
        {
            Thread.Sleep(1);
            cover.Tick();
        }
    }
}

// Which parts show skin.
{
    var worn = WornSkin.Read(JObject.Parse("""
        { "Nodes": [
          { "GamePath": "chara/equipment/e6091/model/c0201e6091_top.mdl", "ActualPath": "C:\\x\\a.mdl", "Children": [
            { "GamePath": "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_bibo.mtrl", "ActualPath": "C:\\x\\b.mtrl", "Children": [ { "GamePath": "shader/sm5/shpk/skin.shpk", "ActualPath": "shader\\sm5\\shpk\\skin.shpk", "Children": [] } ] },
            { "GamePath": "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_bibopube.mtrl", "ActualPath": "C:\\x\\p.mtrl", "Children": [ { "GamePath": "shader/sm5/shpk/skin.shpk", "ActualPath": "", "Children": [] } ] },
            { "GamePath": "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_censorlayer27.mtrl", "ActualPath": "C:\\x\\l.mtrl", "Children": [ { "GamePath": "shader/sm5/shpk/characterglass.shpk", "ActualPath": "C:\\x\\g.shpk", "Children": [] } ] } ] },
          { "GamePath": "chara/equipment/e6091/model/c0201e6091_dwn.mdl", "ActualPath": "C:\\x\\c.mdl", "Children": [
            { "GamePath": "chara/equipment/e6091/material/v0001/mt_c0201e6091_dwn_b.mtrl", "ActualPath": "C:\\x\\d.mtrl", "Children": [ { "GamePath": "shader/sm5/shpk/skin.shpk", "ActualPath": "", "Children": [] } ] } ] },
          { "GamePath": "chara/human/c0801/obj/face/f0104/model/c0801f0104_fac.mdl", "ActualPath": "C:\\x\\f.mdl", "Children": [
            { "GamePath": "chara/human/c0801/obj/face/f0104/material/mt_c0801f0104_fac_a.mtrl", "ActualPath": "C:\\x\\fa.mtrl", "Children": [ { "GamePath": "shader/sm5/shpk/skin.shpk", "ActualPath": "", "Children": [] } ] } ] } ] }
        """));
    Check(worn.Select(w => w.Part).SequenceEqual(["Body", "Legs", "Face"]) && worn[2] is { IsFace: true, Covered: false, Problem: null, Skins: ["chara/human/c0801/obj/face/f0104/material/mt_c0801f0104_fac_a.mtrl"] }, "the face is known apart from the rest");
    Check(worn[0] is { Covered: true, Problem: null, Skins.Count: 1 }, "covered, and body hair is not skin");
    Check(worn[1] is { Covered: false, Problem: not null }, "skin with a material of the clothes cannot be covered, and that is said");
    Check(worn[1].ProblemWith(CensorKind.Latex) is null && worn[1].Own.Count == 1, "but it can become latex");

    const string own = "chara/human/c0801/obj/face/f0001/model/c0801f0001_fac.mdl";
    var plain = WornSkin.Read(JObject.Parse("""
        { "Nodes": [ { "GamePath": null, "ActualPath": "PATH", "Children": [
            { "GamePath": null, "ActualPath": "chara/human/c0801/obj/face/f0001/material/mt_c0801f0001_fac_a.mtrl", "Children": [] } ] } ] }
        """.Replace("PATH", own.Replace("/", @"\\"))));
    Check(plain is [{ IsFace: true, GamePath: own, Problem: null, Skins.Count: 1 }], "a face of the game is known by where it was loaded from");

    var latex = WornSkin.Read(JObject.Parse("""
        { "Nodes": [
          { "GamePath": "chara/equipment/e6091/model/c0201e6091_top.mdl", "ActualPath": "C:\\x\\a.mdl", "Children": [
            { "GamePath": "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_bibo.mtrl", "ActualPath": "C:\\x\\Skin Censor Layer Files\\b.mtrl", "Children": [ { "GamePath": "shader/sm5/shpk/character.shpk", "ActualPath": "", "Children": [] } ] },
            { "GamePath": "chara/equipment/e6091/material/v0001/mt_c0201e6091_top_a.mtrl", "ActualPath": "C:\\x\\d.mtrl", "Children": [ { "GamePath": "shader/sm5/shpk/character.shpk", "ActualPath": "", "Children": [] } ] } ] },
          { "GamePath": "chara/human/c0801/obj/face/f0104/model/c0801f0104_fac.mdl", "ActualPath": "C:\\x\\f.mdl", "Children": [
            { "GamePath": "chara/human/c0801/obj/face/f0104/material/mt_c0801f0104_fac_a.mtrl", "ActualPath": "C:\\x\\fa.mtrl", "Children": [ { "GamePath": "shader/sm5/shpk/skin.shpk", "ActualPath": "", "Children": [] } ] },
            { "GamePath": "chara/human/c0801/obj/face/f0104/material/mt_c0801f0104_censorlayer.mtrl", "ActualPath": "C:\\x\\Skin Censor Layer Files\\b.mtrl", "Children": [ { "GamePath": "shader/sm5/shpk/character.shpk", "ActualPath": "", "Children": [] } ] } ] } ] }
        """));
    Check(latex is [{ Part: "Body", Covered: true, Problem: null, Skins.Count: 1 }, { Part: "Face", Covered: true }], "latex is found again on the skin and on the face");
}

// Only some parts of the body.
{
    HashSet<string> bibo = ["bibo"];
    var body = FakeBody.Make();
    (string Material, System.Numerics.Vector3[] Middles, string[] Triangles, string[] WithKey, System.Numerics.Vector3[] Places, System.Numerics.Vector3[] KeyPlaces) Layer(BodyParts parts, int level = 0) => FakeBody.Read(SkinLayer.Add(body, bibo, true, parts).Data, level, 2);

    var chest = Layer(BodyParts.Chest);
    Check(chest.Material.Contains("censorlayer") && chest.Middles.Length > 100 && chest.Middles.All(m => m is { Z: > 0, Y: > 1.13f and < 1.36f } && MathF.Abs(m.X) < 0.13f), $"the chest alone: {chest.Middles.Length} triangles");
    Check(chest.Middles.Count(m => MathF.Abs(m.X) < 0.01f && m.Y is > 1.19f and < 1.3f) >= 2 * 2 * 5, "with the skin in between");
    Check(chest.Places.Where(p => MathF.Abs(p.X) < 0.01f).Min(p => p.Y) >= chest.Places.Min(p => p.Y) - 0.001f && chest.Places.Count(p => MathF.Abs((p.Y * 50) - MathF.Round(p.Y * 50)) > 0.05f) > 20, "and nothing below, cut through the triangles");
    var butt = Layer(BodyParts.Butt);
    Check(butt.Middles.Length > 100 && butt.Middles.All(m => m.Z < 0 && m.Y < 1.05f), $"the butt alone: {butt.Middles.Length} triangles");
    var crotch = Layer(BodyParts.Crotch);
    Check(crotch.Middles.Length > 10 && crotch.Middles.All(m => m.Z > 0 && m.Y < 1 && MathF.Abs(m.X) < 0.07f) && crotch.Places.All(p => MathF.Abs(p.X) < 0.03f + (0.42f * MathF.Max(p.Y - 0.85f, 0))), $"the crotch alone: {crotch.Middles.Length} triangles");
    var (whole, breasts, private_) = (Layer(BodyParts.WholeChest), Layer(BodyParts.Breasts), Layer(BodyParts.PrivateParts));
    Check(whole.Middles.All(m => m.Z > 0) && FakeBody.Area(breasts.Places) < FakeBody.Area(chest.Places) && FakeBody.Area(chest.Places) < FakeBody.Area(whole.Places) && whole.Places.Max(p => p.Y) >= chest.Places.Max(p => p.Y) && whole.Places.Min(p => p.Y) <= chest.Places.Min(p => p.Y), $"the whole chest is more, and the breasts are less: {FakeBody.Area(whole.Places) * 10000:f0} {FakeBody.Area(chest.Places) * 10000:f0} {FakeBody.Area(breasts.Places) * 10000:f0} cm2");
    Check(breasts.Places.All(p => MathF.Abs(p.X) > 0.005f), "with nothing in the middle");
    Check(private_.Middles.Length > 10 && private_.Places.All(p => MathF.Abs(p.X) < 0.026f && p.Y < 0.85f + 0.0425f) && FakeBody.Area(private_.Places) < FakeBody.Area(crotch.Places) / 2, "the private parts are only a bit of the crotch");
    // Its lowest place is in the middle of a side, and it gets higher to the outside.
    float LowAt(float x) => butt.Places.Where(p => MathF.Abs(MathF.Abs(p.X) - x) < 0.01f).Min(p => p.Y);
    Check(LowAt(0.05f) <= LowAt(0.15f) + 0.001f, "the butt has no corner below");
    var two = Layer(BodyParts.Chest | BodyParts.Butt);
    Check(MathF.Abs(FakeBody.Area(two.Places) - FakeBody.Area(chest.Places) - FakeBody.Area(butt.Places)) < 2e-4f, $"two of them are both, and nothing else: {FakeBody.Area(two.Places) * 10000:f2} {FakeBody.Area(chest.Places) * 10000:f2} {FakeBody.Area(butt.Places) * 10000:f2} cm2");

    var both = SkinLayer.Add(body, bibo, true, BodyParts.Chest | BodyParts.Butt).Data;
    for (var level = 0; level < 2; level++)
    {
        var (cloth, skin, layer) = (FakeBody.Read(both, level, 0), FakeBody.Read(both, level, 1), FakeBody.Read(both, level, 2));
        var (oldCloth, oldSkin) = (FakeBody.Read(body, level, 0), FakeBody.Read(body, level, 1));
        Check(cloth.Middles.SequenceEqual(oldCloth.Middles) && skin.Middles.SequenceEqual(oldSkin.Middles) && skin.WithKey.SequenceEqual(oldSkin.WithKey), $"the rest is as before (level {level})");
        Check(layer.Triangles.Length > 0 && FakeBody.Off(skin.Places, skin.KeyPlaces, layer.Places, layer.KeyPlaces) is < 1e-4f, $"the layer changes with the shape of the skin (level {level})");
    }

    Check(butt.Places.Zip(butt.KeyPlaces).Count(p => p.First != p.Second) > 10, "and there is something that changes");
    Check(FakeBody.Read(SkinLayer.Add(body, bibo).Data, 0, 2).Triangles.SequenceEqual(FakeBody.Read(body, 0, 1).Triangles), "all of it is still all of it");
    var hands = FakeBody.Make(false, 1.1f);
    Check(SkinLayer.Add(hands, bibo, true, (BodyParts)7) is { Data.Length: 0, Found: BodyParts.All }, "a piece without any of them gets nothing");
    Check(SkinLayer.Add(FakeBody.Make(weights: 5), bibo, true, (BodyParts)7) is { Found: (BodyParts)7 }, "clothes of the game are written in another way");
    Check(BodyReport.Of(FakeBody.Make(weights: 5), bibo).Any(l => l.Contains("written as 2/5/5")), "and the report says so");
    var shoes = FakeBody.Make(false, 0);
    var feet = FakeBody.Read(SkinLayer.Add(shoes, bibo, true, BodyParts.Feet).Data, 0, 2);
    Check(feet.Middles.Length > 100 && feet.Middles.All(m => m.Y < 0.42f) && SkinLayer.Add(body, bibo, true, BodyParts.Feet).Data.Length == 0, $"the feet alone: {feet.Middles.Length} triangles");
    var hat = FakeBody.Make(bare: false);
    Check(SkinLayer.Add(hat, bibo) is { Data.Length: 0 } && SkinLayer.Add(hat, bibo, true, BodyParts.Chest) is { Data.Length: 0 }, "a skin that nothing is drawn with is no problem");
    Check(Refused(() => SkinLayer.Add(hat, new HashSet<string> { "gen3" })).Contains("no skin"), "but one that it does not have is");
    var onlyClothes = System.Text.Encoding.Latin1.GetBytes(System.Text.Encoding.Latin1.GetString(hat).Replace("b0001_bibo", "e0001_bibo"));
    Check(SkinLayer.Add(onlyClothes, bibo) is { Data.Length: 0 } && SkinLayer.Add(onlyClothes, bibo, true, BodyParts.Chest) is { Data.Length: 0 }, "a hat for that the game has a skin, but that has none itself, is no problem either");

    // A body can have a mesh with nothing in it, and something that hangs lower than where the legs meet.
    var hollow = FakeBody.Make(empty: true);
    Check(FakeBody.Read(SkinLayer.Add(hollow, bibo, true, BodyParts.Butt).Data, 0, 2).Middles.Length == butt.Middles.Length && SkinLayer.Add(hollow, bibo).Data.Length > 0, "an empty mesh changes nothing");
    var male = FakeBody.Make(hangs: true);
    var (maleParts, maleButt, maleSkin) = (FakeBody.Read(SkinLayer.Add(male, bibo, true, BodyParts.PrivateParts).Data, 0, 2), FakeBody.Read(SkinLayer.Add(male, bibo, true, BodyParts.Butt).Data, 0, 2), FakeBody.Read(male, 0, 1));
    var hanging = maleSkin.Places.Where(p => p.Y < 0.845f).Distinct().ToArray();
    Check(hanging.Length == 10 && hanging.All(h => maleParts.Places.Any(p => System.Numerics.Vector3.Distance(p, h) < 1e-4f)), $"all {hanging.Length} corners of what hangs are a private part");
    Check(BodyReport.Of(male, bibo).Any(l => l.Contains("legs meet 0.850")) && MathF.Abs(FakeBody.Area(maleButt.Places) - FakeBody.Area(butt.Places)) < 1e-4f, "and the rest is where it was");
    Check(BodyReport.Of(hat, bibo).Any(l => l == "materials that nothing uses: bibo"), "and that is in the report");
    Check(BodyFinder.Names((BodyParts)7, true) == "chest, butt, crotch and face" && BodyFinder.Names(BodyParts.WholeChest | BodyParts.PrivateParts) == "whole chest and private parts", "they have names");

    // What the menu does.
    var menu = new Settings();
    BodyParts Body(Action change)
    {
        change();
        return menu.Style.Parts;
    }

    Check(menu.Style is { Face: false, Parts: BodyParts.All } && !BodyFinder.Each.Any(menu.Has), "the menu starts with all, and no part is ticked");
    Check(Body(() => menu.Toggle(BodyParts.Chest)) == BodyParts.Chest && Body(() => menu.Toggle(BodyParts.Feet)) == (BodyParts.Chest | BodyParts.Feet), "a part is instead of all, and others come with it");
    Check(Body(menu.ToggleAll) == BodyParts.All && Body(() => menu.Toggle(BodyParts.Butt)) == BodyParts.Butt && Body(() => menu.Toggle(BodyParts.Butt)) == BodyParts.None && Body(menu.ToggleAll) == BodyParts.All && Body(menu.ToggleAll) == BodyParts.None, "all is instead of the parts, and there can be nothing");
    menu.Face = true;
    menu.Kind = CensorKind.Latex;
    Check(menu.Style is { Parts: BodyParts.None, Face: true, Same: false, StandIn: false } && Body(menu.ToggleAll) == BodyParts.All && menu.Style.Same && Body(menu.ToggleAll) == BodyParts.None, "the face is apart from that");
    var groups = new Settings();
    groups.Choose(BodyParts.WholeChest);
    groups.Toggle(BodyParts.Butt);
    Check(groups.Parts == (BodyParts.WholeChest | BodyParts.Butt), "one of the chest ticks it");
    groups.Choose(BodyParts.Breasts);
    groups.Choose(BodyParts.PrivateParts);
    Check(groups.Parts == (BodyParts.Breasts | BodyParts.Butt | BodyParts.PrivateParts), "there is only one of each");
    groups.Toggle(BodyParts.Chest);
    Check(groups.Parts == (BodyParts.Butt | BodyParts.PrivateParts), "and it goes with the tick");
    groups.Toggle(BodyParts.Chest);
    Check(groups.Parts == (BodyParts.Breasts | BodyParts.Butt | BodyParts.PrivateParts), "and comes back as it was");
    groups.ToggleAll();
    groups.Choose(BodyParts.Chest);
    Check(groups.Parts == BodyParts.Chest, "a kind of chest is instead of all, too");
    Check(Body(() => menu.Toggle(BodyParts.Butt)) == BodyParts.All && Body(() => menu.Kind = CensorKind.Color) == BodyParts.Butt && Body(() => menu.Toggle(BodyParts.Butt)) == BodyParts.None, "latex is on all of the body");

    var report = string.Join('\n', BodyReport.Of(body, bibo));
    Check(report.Contains("j_mune_l") && report.Contains($"WholeChest {whole.Middles.Length}, Chest {chest.Middles.Length}, Breasts {breasts.Middles.Length}, Butt {butt.Middles.Length}, Crotch {crotch.Middles.Length}, PrivateParts {private_.Middles.Length}") && report.Contains("clothes:") && !report.Contains("top_a"), "the report says what is found, without the names of the clothes");
    Check(BodyReport.Of([1, 2, 3], bibo).Single().StartsWith("cannot be read"), "and a broken file is no problem");

    // The whole way. The legs are the body here, and the gloves have nothing.
    var game = new FakeGame { Wear = [FakeGame.Worn("chara/x_top.mdl", "Body"), FakeGame.Worn("chara/x_glv.mdl", "Hands")] };
    game.Files["chara/x_top.mdl"] = body;
    foreach (var glove in (string[])["chara/x_glv.mdl", "chara/y_glv.mdl"])
        game.Files[glove] = hands;
    var now = 0L;
    var lines = new List<string>();
    var cover = new CensorCover(game, lines.Add, () => now);
    void Run(int ms)
    {
        for (var end = now + ms; now < end || cover.Busy; now += 16)
        {
            cover.Tick();
            game.Frame();
            Thread.Sleep(cover.Making ? 1 : 0);
        }
    }

    var some = new CensorStyle(CensorKind.Blocks3D, 20, 1.5f, Parts: BodyParts.Chest | BodyParts.Butt);
    cover.Cover(some);
    Run(6000);
    Check(cover is { On: true, Failed: false, Said: "The layer is on, only on your chest and butt." } && game.Redraws == 1, $"only the parts are covered, with one redraw: {cover.Said} {game.Redraws}");
    Check(cover.PartsOn("chara/x_top.mdl") == some.Parts && cover.HasNone("chara/x_glv.mdl") && !game.On!.ContainsKey("chara/x_glv.mdl") && cover.TakeNews() is null, "the gloves are left alone, and nobody is warned about them");
    game.Wear = [game.Wear[0], FakeGame.Worn("chara/y_glv.mdl", "Hands")];
    Run(6000);
    Check(game.Redraws == 1 && cover.HasNone("chara/y_glv.mdl") && cover is { On: true, Failed: false } && cover.TakeNews() is null, "other gloves need no redraw");
    game.Files["chara/y_top.mdl"] = body;
    game.Wear = [FakeGame.Worn("chara/y_top.mdl", "Body"), game.Wear[1]];
    Run(6000);
    Check(game.Redraws == 2 && cover.PartsOn("chara/y_top.mdl") == some.Parts && game.Gaps == 0, "but another top does");
    var told = string.Join('\n', cover.Describe()());
    Check(told.Contains("Hands, has nothing to cover") && told.Contains("Body, covered: Chest, Butt") && told.Contains("j_mune_r"), "the log has all of that");

    game.Wear = [game.Wear[1]];
    cover.Off();
    Run(3000);
    cover.Cover(some);
    Run(3000);
    Check(cover is { On: true, Failed: false } && cover.Said == "The layer is on, but there is nothing to cover. No skin of your chest or butt was found on what you wear.", "it says when there is nothing: " + cover.Said);
    game.Wear = [FakeGame.Worn("chara/x_top.mdl", "Body")];
    Run(6000);
    Check(cover.PartsOn("chara/x_top.mdl") == some.Parts, "and covers them as soon as they can be seen");
    game.Files["chara/x_met.mdl"] = hat;
    game.Wear = [game.Wear[0], FakeGame.Worn("chara/x_met.mdl", "Head")];
    cover.Cover(some with { Parts = BodyParts.All });
    Run(3000);
    Check(cover.HasNone("chara/x_met.mdl") && cover.TakeNews() is null, "a hat without skin is left alone");
    var redraws = game.Redraws;
    var usual = game.Wear;
    (game.Wear, game.Whose) = ([], new Guid(9, 2, 3, new byte[8]));
    Run(3000);
    Check(game.Redraws == redraws && cover.TakeNews() is null && !cover.Failed, "it waits while nothing can be seen of you");
    game.Wear = usual;
    Run(3000);
    Check(cover is { On: true, Said: "The layer is on." } && cover.PartsOn("chara/x_top.mdl") is null, "all of it is one press away");

    // Only the face, which is a body here too.
    game.Files["chara/x_fac.mdl"] = body;
    game.Wear = [FakeGame.Worn("chara/x_top.mdl", "Body"), new WornModel("Face", "chara/x_fac.mdl", [FakeGame.Material("bibo")], false, null, true)];
    cover.Off();
    Run(3000);
    cover.Cover(some with { Parts = BodyParts.None, Face = true });
    Run(6000);
    Check(cover is { On: true, Failed: false, Said: "The layer is on, only on your face." } && game.On!.ContainsKey("chara/x_fac.mdl") && !game.On.ContainsKey("chara/x_top.mdl") && cover.TakeNews() is null, "the face alone: " + cover.Said);
    redraws = game.Redraws;
    game.Wear = [FakeGame.Worn("chara/y_top.mdl", "Body"), game.Wear[1]];
    Run(6000);
    Check(game.Redraws == redraws && !game.On!.ContainsKey("chara/y_top.mdl") && cover.TakeNews() is null, "and then the clothes do not matter");
}

Console.WriteLine(bad == 0 ? "ALL OK" : $"{bad} FAILED");
return bad == 0 ? 0 : 1;

// Whether a glass shader is the changed one: only that one knows the settings for the pull, the mode and the size.
static bool Fits(byte[] shader) => new uint[] { 0xB61D7498, 0xAE4F649C, 0x7801E004 }.All(id => shader.AsSpan().IndexOf(BitConverter.GetBytes(id)) >= 0);

static string Refused(Action action)
{
    try
    {
        action();
        return string.Empty;
    }
    catch (InvalidDataException ex)
    {
        return ex.Message;
    }
}
