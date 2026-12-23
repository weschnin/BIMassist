using BIMassist.Ava.Core;

internal static class ExportDestinationTests
{
    public static void Run(Action<string, Action> test)
    {
        test("the shared export adapter protects configured settings even without caller paths", () => InDirectory(directory =>
        {
            const string variable = "BIMASSIST_AVA_PARAMETER_CHOICES";
            var old = Environment.GetEnvironmentVariable(variable);
            string path = Path.Combine(directory, "protected.txt");
            try
            {
                Environment.SetEnvironmentVariable(variable, path);
                ExpectRejected(() => AvaExportDestination.NewFile(path));
                Equal(false, File.Exists(path));
                File.WriteAllText(path, "settings bytes");
                ExpectRejected(() => AvaExportDestination.Choose(path, [], _ => throw new Exception("Settings prompted")));
                Equal("settings bytes", File.ReadAllText(path));

                string changed = Path.Combine(directory, "new-settings.txt");
                var choice = AvaExportDestination.NewFile(changed);
                ExpectRejected(() => choice.SavePrepared(changed, output =>
                {
                    output.WriteByte(42);
                    Environment.SetEnvironmentVariable(variable, changed);
                }));
                Equal(false, File.Exists(changed));
            }
            finally { Environment.SetEnvironmentVariable(variable, old); }
        }));

        if (Environment.GetEnvironmentVariable("BIMASSIST_AVA_TEST_NETWORK_DIR") is { Length: > 0 } networkRoot
            && Environment.GetEnvironmentVariable("BIMASSIST_AVA_TEST_NETWORK_LOCAL_DIR") is { Length: > 0 } localRoot)
        {
            test("measured X31 and X82 create and explicitly replace on the supplied filesystem", () => InNetworkDirectory(networkRoot, localRoot, (remote, local) =>
            {
                var run = MeasuredRun();
                var updated = run with { Records = [run.Records.Single() with { Result = 9m }] };
                foreach (var (extension, save) in new (string, Action<string, AvaQuantityRun, AvaExportDestination?>)[]
                {
                    (".x31", AvaQuantityRunExport.SaveX31), (".x82", AvaQuantityRunExport.SaveX82)
                })
                {
                    var path = Path.Combine(remote, "measured" + extension);
                    var readBack = Path.Combine(local, "measured" + extension);
                    save(path, run, null);
                    var before = File.ReadAllBytes(readBack);
                    Equal<AvaExportDestination?>(null, AvaExportDestination.Choose(path, [], _ => false));
                    ExpectIo(() => save(path, updated, null));
                    Equal(true, before.SequenceEqual(File.ReadAllBytes(readBack)));
                    var stale = AvaExportDestination.Choose(path, [], _ => true)!;
                    File.WriteAllText(readBack, "changed since consent");
                    ExpectIo(() => save(path, updated, stale));
                    Equal("changed since consent", File.ReadAllText(readBack));
                    save(path, updated, AvaExportDestination.Choose(path, [], _ => true));
                    var expected = extension == ".x31" ? AvaQuantityRunExport.SerializeX31(updated) : AvaQuantityRunExport.SerializeX82(updated);
                    Equal(expected, File.ReadAllText(readBack));
                }
                Equal(2, Directory.GetFiles(local).Length);
            }));

            test("attempt report creates and explicitly replaces with protection across path aliases", () => InNetworkDirectory(networkRoot, localRoot, (remote, local) =>
            {
                string path = Path.Combine(remote, "report.txt"), readBack = Path.Combine(local, "report.txt");
                var first = AvaQuantityAttemptReport.NotStarted(null, false, "first attempt");
                var next = AvaQuantityAttemptReport.NotStarted(null, false, "next attempt");
                Equal(true, first.Save(path, _ => throw new Exception("A new report prompted")));
                var before = File.ReadAllBytes(readBack);
                Equal(false, next.Save(path, _ => false));
                Equal(true, before.SequenceEqual(File.ReadAllBytes(readBack)));
                Equal(true, next.Save(path, selected => { Equal(path, selected); return true; }));
                Equal(next.Text + Environment.NewLine, File.ReadAllText(readBack));
                foreach (var (selectedRoot, protectedRoot) in new[] { (remote, local), (local, remote) })
                foreach (var name in new[] { "report.txt", "absent-settings.json" })
                    ExpectRejected(() => AvaExportDestination.Choose(Path.Combine(selectedRoot, name), [Path.Combine(protectedRoot, name)],
                        _ => throw new Exception("A protected alias prompted")));
                Equal(1, Directory.GetFiles(local).Length);
            }));

            test("Excel, catalog X82 and BGK XML use checked publication on the supplied filesystem", () => InNetworkDirectory(networkRoot, localRoot, (remote, local) =>
            {
                string workbookPath = Path.Combine(remote, "table.xlsx");
                var table = new AvaQuantityTable([new("amount", "Quantity", 100)], [new object?[] { 5m }]);
                AvaQuantityXlsxWriter.Save(workbookPath, table);
                var workbookLocal = Path.Combine(local, "table.xlsx");
                byte[] originalWorkbook = File.ReadAllBytes(workbookLocal);
                Equal<AvaExportDestination?>(null, AvaExportDestination.Choose(workbookPath, [], _ => false));
                Equal(true, originalWorkbook.SequenceEqual(File.ReadAllBytes(workbookLocal)));
                AvaExportDestination.Choose(workbookPath, [], _ => true)!.SavePrepared(workbookPath, stream =>
                    AvaQuantityXlsxWriter.WriteAndVerify(stream, table with { Rows = [new object?[] { 11m }] }));
                using (var workbook = System.IO.Compression.ZipFile.OpenRead(workbookLocal))
                using (var reader = new StreamReader(workbook.GetEntry("xl/worksheets/sheet1.xml")!.Open()))
                    Equal(true, reader.ReadToEnd().Contains(">11<", StringComparison.Ordinal));

                var template = TemplateJson.Deserialize(MeasuredRun().TemplateJson);
                string catalogPath = Path.Combine(remote, "catalog.x82");
                X82QuantityWriter.SaveCatalog(catalogPath, template, supplementsOnly: false);
                var catalogLocal = Path.Combine(local, "catalog.x82");
                byte[] originalCatalog = File.ReadAllBytes(catalogLocal);
                ExpectIo(() => X82QuantityWriter.SaveCatalog(catalogPath, template, supplementsOnly: false));
                Equal(true, originalCatalog.SequenceEqual(File.ReadAllBytes(catalogLocal)));

                string bgkPath = Path.Combine(remote, "bgk.xml");
                var bgk = new Catalog<BgkEntry>(new("source.xml", "xml", ""), [new("01", "Original", "", [])]);
                BgkManagerCatalogWriter.Save(bgkPath, bgk);
                string updatedXml = BgkManagerCatalogWriter.Serialize(bgk with { Entries = [new("01", "Updated", "", [])] });
                Equal(false, BgkManagerCatalogWriter.ReplaceConfigured(bgkPath, updatedXml, [], () => { }, _ => false));
                Equal(BgkManagerCatalogWriter.Serialize(bgk), File.ReadAllText(Path.Combine(local, "bgk.xml")));
                Equal(true, BgkManagerCatalogWriter.ReplaceConfigured(bgkPath, updatedXml, [], () => { }, _ => true));
                Equal(updatedXml, File.ReadAllText(Path.Combine(local, "bgk.xml")));
                Equal(3, Directory.GetFiles(local).Length);
            }));

            test("a late arrival on the supplied filesystem survives rollback and the original stays at recovery", () => InNetworkDirectory(networkRoot, localRoot, (remote, local) =>
            {
                const string target = "target.txt", recovery = "recovery.bak";
                var path = Path.Combine(remote, target);
                File.WriteAllText(path, "original bytes");
                using (var directory = AvaExportWindows.OpenDirectory(path))
                using (var stage = directory.CreateStaging("stage.tmp"))
                using (var original = directory.OpenTarget(target, forRename: true)!)
                {
                    try
                    {
                        AvaExportDestination.PublishReplacement(() => directory.MoveAndVerify(original, recovery), () =>
                        {
                            File.WriteAllText(Path.Combine(local, target), "late arrival");
                            directory.MoveAndVerify(stage, target);
                        }, () => directory.MoveAndVerify(original, target), Path.Combine(remote, recovery));
                        throw new Exception("A collision was overwritten");
                    }
                    catch (IOException ex) when (ex.Message.Contains(Path.Combine(remote, recovery), StringComparison.Ordinal)) { }
                    Equal(true, directory.TryDeleteStagingIfStillNamed(stage, "stage.tmp", target));
                }
                Equal("late arrival", File.ReadAllText(Path.Combine(local, target)));
                Equal("original bytes", File.ReadAllText(Path.Combine(local, recovery)));
                Equal(2, Directory.GetFiles(local).Length);
            }));
        }

        test("measured X31 replaces a prior export in a compressed NTFS folder without dropping compression", () => InDirectory(directory =>
        {
            SetCompression(directory, compressed: true);
            var path = Path.Combine(directory, "Mengenermittlung.x31");
            var run = MeasuredRun();
            AvaQuantityRunExport.SaveX31(path, run);
            var before = File.ReadAllBytes(path);
            Equal(true, File.GetAttributes(path).HasFlag(FileAttributes.Compressed));
            Equal("5", X31ReviewReader.ReadFileForViewer(path, evaluateReb91: X31Writer.EvaluateReb91).Rows.Single().Result);

            var updated = run with { Records = [run.Records.Single() with { Result = 9m }] };
            Equal<AvaExportDestination?>(null, AvaExportDestination.Choose(path, [], _ => false));
            Equal(true, before.SequenceEqual(File.ReadAllBytes(path)));
            var consent = AvaExportDestination.Choose(path, [], selected => { Equal(path, selected); return true; })!;
            var other = Path.Combine(directory, "other.x31");
            ExpectRejected(() => AvaQuantityRunExport.SaveX31(other, updated, consent));
            Equal(false, File.Exists(other));

            AvaQuantityRunExport.SaveX31(path, updated, consent);
            Equal(false, before.SequenceEqual(File.ReadAllBytes(path)));
            Equal(AvaQuantityRunExport.SerializeX31(updated), File.ReadAllText(path));
            var row = X31ReviewReader.ReadFileForViewer(path, evaluateReb91: X31Writer.EvaluateReb91).Rows.Single();
            Equal("9", row.Result);
            Equal("42", row.Comment);
            Equal(true, File.GetAttributes(path).HasFlag(FileAttributes.Compressed));
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("measured X31 refuses replacement that would lose file-specific compression", () => InDirectory(directory =>
        {
            SetCompression(directory, compressed: false);
            var path = Path.Combine(directory, "compressed.x31");
            var run = MeasuredRun();
            AvaQuantityRunExport.SaveX31(path, run);
            SetCompression(path, compressed: true);
            var before = File.ReadAllBytes(path);
            var choice = AvaExportDestination.Choose(path, [], _ => true)!;
            ExpectIo(() => AvaQuantityRunExport.SaveX31(path, run, choice));
            Equal(true, File.GetAttributes(path).HasFlag(FileAttributes.Compressed));
            Equal(true, before.SequenceEqual(File.ReadAllBytes(path)));
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("measured X31 never clears read-only to replace an export", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "read-only.x31");
            var run = MeasuredRun();
            AvaQuantityRunExport.SaveX31(path, run);
            var before = File.ReadAllBytes(path);
            var original = File.GetAttributes(path);
            File.SetAttributes(path, original | FileAttributes.ReadOnly);
            try
            {
                var choice = AvaExportDestination.Choose(path, [], _ => true)!;
                ExpectIo(() => AvaQuantityRunExport.SaveX31(path, run, choice));
                Equal(original | FileAttributes.ReadOnly, File.GetAttributes(path));
                Equal(true, before.SequenceEqual(File.ReadAllBytes(path)));
                Equal(1, Directory.GetFiles(directory).Length);
            }
            finally { File.SetAttributes(path, original); }
        }));
        test("a measured X31 still open without delete sharing survives approved replacement", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "open.x31");
            var run = MeasuredRun();
            AvaQuantityRunExport.SaveX31(path, run);
            var before = File.ReadAllBytes(path);
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var choice = AvaExportDestination.Choose(path, [], _ => true)!;
                ExpectIo(() => AvaQuantityRunExport.SaveX31(path, run, choice));
            }
            Equal(true, before.SequenceEqual(File.ReadAllBytes(path)));
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("measured X31 rechecks protected destinations even after consent in a compressed folder", () => InDirectory(directory =>
        {
            SetCompression(directory, compressed: true);
            var run = MeasuredRun();
            var path = Path.Combine(directory, "protected.x31");
            AvaQuantityRunExport.SaveX31(path, run);
            var before = File.ReadAllBytes(path);
            var confirmations = 0;
            ExpectRejected(() => AvaExportDestination.Choose(path, [path], _ =>
                throw new Exception("A protected destination must not be offered for replacement.")));
            string[] currentProtected = [];
            var consent = AvaExportDestination.Choose(path, [], selected =>
            {
                Equal(path, selected);
                confirmations++;
                currentProtected = [path];
                return true;
            }, currentProtectedPaths: () => currentProtected)!;
            ExpectRejected(() => AvaQuantityRunExport.SaveX31(path, run, consent));
            Equal(1, confirmations);
            Equal(true, before.SequenceEqual(File.ReadAllBytes(path)));
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("measured X31 cannot replace renamed source LV bytes even with consent", () => InDirectory(directory =>
        {
            var run = MeasuredRun();
            var source = TemplateJson.Deserialize(run.TemplateJson).LvCatalog.Source;
            var original = Convert.FromBase64String(source.X82SnapshotBase64!);
            var path = Path.Combine(directory, "renamed-source.x31");
            File.WriteAllBytes(path, original);
            // Deliberately omit the host's stamp: the measured writer must also protect its own snapshot.
            var consent = AvaExportDestination.Choose(path, [], _ => true)!;
            ExpectRejected(() => AvaQuantityRunExport.SaveX31(path, run, consent));
            Equal(true, original.SequenceEqual(File.ReadAllBytes(path)));
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("checked picker protects portable source bytes and basenames before offering overwrite", () => InDirectory(directory =>
        {
            var original = System.Text.Encoding.UTF8.GetBytes("immutable source catalog snapshot");
            var source = new SourceStamp("source.x82", "x82", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)));
            var sourceDirectory = Directory.CreateDirectory(Path.Combine(directory, "elsewhere")).FullName;
            foreach (var name in new[] { "source.x82", "renamed.x31", "renamed.xlsx", "modified/SOURCE.X82" })
            {
                var path = Path.Combine(sourceDirectory, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var bytes = name.StartsWith("modified/", StringComparison.Ordinal) ? new byte[] { 3, 2, 1 } : original;
                File.WriteAllBytes(path, bytes);
                try
                {
                    ChooseWithSource(path, source, _ => throw new Exception("Source catalog was offered for overwrite"));
                    throw new Exception("Source catalog acquired overwrite permission");
                }
                catch (InvalidDataException ex)
                {
                    if (!ex.Message.Contains("Dateinamen", StringComparison.Ordinal)) throw new Exception("Missing new-output-name guidance");
                }
                if (!bytes.SequenceEqual(File.ReadAllBytes(path))) throw new Exception("Source changed during selection");
            }
            var unrelated = Path.Combine(directory, "unrelated.x82");
            File.WriteAllText(unrelated, "previous measured output");
            var confirmations = 0;
            ChooseWithSource(unrelated, source, _ => { confirmations++; return true; })!
                .Save(unrelated, temp => File.WriteAllText(temp, "new export"));
            Equal(1, confirmations); Equal("new export", File.ReadAllText(unrelated));
            var newPath = Path.Combine(directory, "source.x82");
            ChooseWithSource(newPath, source, _ => throw new Exception("New path prompted"))!
                .Save(newPath, temp => File.WriteAllText(temp, "new export"));
            Equal("new export", File.ReadAllText(newPath));
        }));
        test("shared destination publishes real XLSX output after explicit replacement consent", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "table.xlsx");
            var table = new AvaQuantityTable([new("value", "Quantity", 100)], [new object?[] { 5m }]);
            var newDestination = AvaExportDestination.Choose(path, [], _ => throw new Exception("New path prompted"))!;
            newDestination.SavePrepared(path, output => AvaQuantityXlsxWriter.WriteAndVerify(output, table));
            var previous = File.ReadAllBytes(path);
            if (AvaExportDestination.Choose(path, [], _ => false) != null) throw new Exception("Cancellation ignored");
            if (!previous.SequenceEqual(File.ReadAllBytes(path))) throw new Exception("Cancel altered workbook");
            var replacement = AvaExportDestination.Choose(path, [], _ => true)!;
            replacement.SavePrepared(path, output => AvaQuantityXlsxWriter.WriteAndVerify(output,
                table with { Rows = [new object?[] { 9m }] }));
            using var workbook = System.IO.Compression.ZipFile.OpenRead(path);
            using var reader = new StreamReader(workbook.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            if (!reader.ReadToEnd().Contains(">9<", StringComparison.Ordinal)) throw new Exception("Workbook replacement lost measured value");
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("overwrite consent is stale if destination bytes change even with restored metadata", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "existing.x82");
            File.WriteAllText(path, "old bytes");
            var timestamp = File.GetLastWriteTimeUtc(path);
            var destination = AvaExportDestination.Choose(path, [], _ => true)!;
            File.WriteAllText(path, "new bytes");
            File.SetLastWriteTimeUtc(path, timestamp);
            ExpectIo(() => destination.Save(path, temporary => File.WriteAllText(temporary, "export")));
            Equal("new bytes", File.ReadAllText(path));
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("overwrite consent binds the state before confirmation and is rechecked after prepare", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "existing.x82");
            File.WriteAllText(path, "before prompt");
            var destination = AvaExportDestination.Choose(path, [], _ => { File.WriteAllText(path, "during prompt"); return true; })!;
            ExpectIo(() => destination.Save(path, temporary => File.WriteAllText(temporary, "export")));
            Equal("during prompt", File.ReadAllText(path));
            destination = AvaExportDestination.Choose(path, [], _ => true)!;
            ExpectIo(() => destination.Save(path, temporary =>
            {
                File.WriteAllText(temporary, "export");
                File.WriteAllText(path, "during prepare");
            }));
            Equal("during prepare", File.ReadAllText(path));
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("overwrite consent is single use even when content stays identical", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "existing.x82");
            File.WriteAllText(path, "export");
            var destination = AvaExportDestination.Choose(path, [], _ => true)!;
            destination.Save(path, temporary => File.WriteAllText(temporary, "export"));
            ExpectIo(() => destination.Save(path, temporary => File.WriteAllText(temporary, "second export")));
            Equal("export", File.ReadAllText(path));
        }));
        test("cancel and default new-file choice never replace even an empty picker file", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "picker.x82");
            File.WriteAllBytes(path, []);
            var confirms = 0;
            var cancelled = AvaExportDestination.Choose(path, [], _ => { confirms++; return false; });
            if (cancelled != null) throw new Exception("Cancel returned an authorized destination");
            Equal(1, confirms);
            ExpectIo(() => AvaExportDestination.NewFile(path).Save(path, temp => File.WriteAllText(temp, "export")));
            Equal(0L, new FileInfo(path).Length);
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("new destination creation races never acquire overwrite permission", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "new.x82");
            var destination = AvaExportDestination.NewFile(path, []);
            ExpectIo(() => destination.Save(path, temporary =>
            {
                File.WriteAllText(temporary, "export");
                File.WriteAllText(path, "concurrent writer");
            }));
            Equal("concurrent writer", File.ReadAllText(path));
        }));
        test("GAEB new-file policy publishes absent targets and rejects existing or protected ones", () => InDirectory(directory =>
        {
            foreach (var extension in new[] { ".x31", ".x82" })
            {
                var path = Path.Combine(directory, "Mengenermittlung" + extension);
                var destination = AvaExportDestination.NewFile(path, [Path.Combine(directory, "Quelle.x82")]);
                Equal(false, File.Exists(path));
                destination.Save(path, temporary => File.WriteAllText(temporary, "GAEB"));
                ExpectIo(() => AvaExportDestination.NewFile(path, []));
                Equal("GAEB", File.ReadAllText(path));
                try
                {
                    AvaExportDestination.NewFile(path, [path]);
                    throw new Exception("Protected path allowed");
                }
                catch (InvalidDataException) { }
            }
            Equal(2, Directory.GetFiles(directory).Length);
        }));
        test("protected project template workspace and LV paths cannot request consent including case and dot aliases", () => InDirectory(directory =>
        {
            foreach (var name in new[] { "project.rvt", "template.json", "workspace.json", "source.x82" })
            {
                var path = Path.Combine(directory, name);
                File.WriteAllText(path, "protected");
                foreach (var selected in new[] { path, path.ToUpperInvariant(), Path.Combine(directory, ".", name) })
                {
                    try
                    {
                        AvaExportDestination.Choose(selected, [path], _ => throw new Exception("Protected path prompted"));
                        throw new Exception("Protected path allowed");
                    }
                    catch (InvalidDataException) { }
                }
                Equal("protected", File.ReadAllText(path));
            }
        }));
        test("a junction ancestor cannot offer protected files or new output for export", () => InDirectory(directory =>
        {
            var actual = Directory.CreateDirectory(Path.Combine(directory, "actual")).FullName;
            var alias = Path.Combine(directory, "junction");
            using var command = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/d /c mklink /J \"{alias}\" \"{actual}\"") { UseShellExecute = false, CreateNoWindow = true });
            command!.WaitForExit();
            Equal(0, command.ExitCode);
            try
            {
                foreach (var name in new[] { "project.rvt", "template.json", "workspace.json", "source.x82", "new.x82" })
                {
                    var original = Path.Combine(actual, name);
                    var exists = name != "new.x82";
                    if (exists) File.WriteAllText(original, name);
                    ExpectRejected(() => AvaExportDestination.Choose(Path.Combine(alias, name), exists ? [original] : [],
                        _ => throw new Exception("A junction alias prompted for consent")));
                    if (exists) Equal(name, File.ReadAllText(original));
                    else Equal(false, File.Exists(original));
                }
            }
            finally { Directory.Delete(alias); }
        }));
        test("hard-linked destinations cannot offer overwrite even with a different name", () => InDirectory(directory =>
        {
            var original = Path.Combine(directory, "source.x82");
            var alias = Path.Combine(directory, "output.x82");
            File.WriteAllText(original, "protected");
            if (!CreateHardLink(alias, original, IntPtr.Zero))
                throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            ExpectRejected(() => AvaExportDestination.Choose(alias, [original],
                _ => throw new Exception("A hard link prompted for consent")));
            Equal("protected", File.ReadAllText(original));
            Equal("protected", File.ReadAllText(alias));
        }));
        test("ordinary paths cannot replace a protected file known only through a directory junction", () => InDirectory(directory =>
        {
            var actual = Directory.CreateDirectory(Path.Combine(directory, "actual")).FullName;
            var alias = Path.Combine(directory, "junction");
            using var command = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/d /c mklink /J \"{alias}\" \"{actual}\"") { UseShellExecute = false, CreateNoWindow = true });
            command!.WaitForExit();
            Equal(0, command.ExitCode);
            try
            {
                var existing = Path.Combine(actual, "source.x82");
                File.WriteAllText(existing, "source bytes");
                ExpectRejected(() => AvaExportDestination.Choose(existing, [Path.Combine(alias, "source.x82")],
                    _ => throw new Exception("A protected junction target prompted for consent")));
                var absent = Path.Combine(actual, "workspace.json");
                ExpectRejected(() => AvaExportDestination.Choose(absent, [Path.Combine(alias, "workspace.json")], _ => true));
                Equal("source bytes", File.ReadAllText(existing));
                Equal(false, File.Exists(absent));
            }
            finally { Directory.Delete(alias); }
        }));
        test("newly protected workspace/template paths invalidate previously confirmed consent", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "existing.x82");
            File.WriteAllText(path, "workspace or template bytes");
            string[] current = [];
            var choice = AvaExportDestination.Choose(path, [], _ => { current = [path]; return true; },
                currentProtectedPaths: () => current)!;
            ExpectRejected(() => choice.SavePrepared(path, output => output.WriteByte(42)));
            Equal("workspace or template bytes", File.ReadAllText(path));
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("an empty regular file can be replaced only with explicit consent", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "empty.x82");
            File.WriteAllBytes(path, []);
            var choice = AvaExportDestination.Choose(path, [], _ => true)!;
            choice.SavePrepared(path, output => output.WriteByte(42));
            Equal(42, (int)File.ReadAllBytes(path).Single());
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("confirmed replacement preserves existing named streams rather than discarding them", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "stream.x82");
            File.WriteAllText(path, "existing");
            File.WriteAllText(path + ":preserve", "metadata bytes");
            var choice = AvaExportDestination.Choose(path, [], _ => true)!;
            ExpectIo(() => choice.SavePrepared(path, output => output.WriteByte(42)));
            Equal("existing", File.ReadAllText(path));
            Equal("metadata bytes", File.ReadAllText(path + ":preserve"));
            Equal(1, Directory.GetFiles(directory).Length);
        }));
        test("recovery never overwrites a file inserted between the two native publication renames", () => InDirectory(directory =>
        {
            const string name = "output.x82", recoveryName = "recovery.bak";
            var path = Path.Combine(directory, name);
            var recovery = Path.Combine(directory, recoveryName);
            File.WriteAllText(path, "approved original");
            using var pin = AvaExportWindows.OpenDirectory(path);
            using var staging = pin.CreateStaging("prepared.tmp");
            using var original = pin.OpenTarget(name, forRename: true)!;
            using var substitute = AvaExportWindows.BorrowReadStream(original);
            ExpectIo(() => File.Move(path, Path.Combine(directory, "early-swap.x82")));
            try
            {
                AvaExportDestination.PublishReplacement(() =>
                {
                    pin.RenameSibling(original, recoveryName);
                    File.WriteAllText(path, "late arrival");
                }, () => pin.RenameSibling(staging, name), () => pin.RenameSibling(original, name), recovery);
                throw new Exception("Publication overwrote the late arrival");
            }
            catch (IOException error)
            {
                if (!error.Message.Contains(recovery, StringComparison.Ordinal)) throw;
            }
            Equal("late arrival", File.ReadAllText(path));
            using var originalReader = new StreamReader(substitute);
            Equal("approved original", originalReader.ReadToEnd());
        }));
        test("identical bytes and timestamps on a different file do not inherit overwrite consent", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "output.x82");
            var substitute = Path.Combine(directory, "other.x82");
            File.WriteAllText(path, "same");
            File.Copy(path, substitute);
            File.SetCreationTimeUtc(substitute, File.GetCreationTimeUtc(path));
            File.SetLastWriteTimeUtc(substitute, File.GetLastWriteTimeUtc(path));
            var consent = AvaExportDestination.Choose(path, [], _ => true)!;
            File.Move(path, Path.Combine(directory, "retired.x82"));
            File.Move(substitute, path);
            ExpectIo(() => consent.Save(path, temporary => File.WriteAllText(temporary, "unapproved replacement")));
            Equal("same", File.ReadAllText(path));
        }));
        test("a renamed destination directory invalidates both new and replacement choices", () => InDirectory(directory =>
        {
            var parent = Directory.CreateDirectory(Path.Combine(directory, "output")).FullName;
            var path = Path.Combine(parent, "output.x82");
            File.WriteAllText(path, "same");
            var replacement = AvaExportDestination.Choose(path, [], _ => true)!;
            var newPath = Path.Combine(parent, "new.x31");
            var newFile = AvaExportDestination.Choose(newPath, [], _ => throw new Exception("New file prompted"))!;
            Directory.Move(parent, Path.Combine(directory, "retired"));
            Directory.CreateDirectory(parent);
            File.Move(Path.Combine(directory, "retired", "output.x82"), path);
            ExpectIo(() => replacement.Save(path, temporary => File.WriteAllText(temporary, "unapproved replacement")));
            ExpectIo(() => newFile.Save(newPath, temporary => File.WriteAllText(temporary, "unapproved new file")));
            Equal("same", File.ReadAllText(path));
            Equal(false, File.Exists(newPath));
        }));
        test("destination ancestors cannot be renamed while staging an export", () => InDirectory(directory =>
        {
            var parent = Directory.CreateDirectory(Path.Combine(directory, "output", "nested")).FullName;
            var path = Path.Combine(parent, "export.x31");
            AvaExportDestination.NewFile(path).Save(path, temporary =>
            {
                ExpectIo(() => Directory.Move(Path.GetDirectoryName(parent)!, Path.Combine(directory, "redirected")));
                File.WriteAllText(temporary, "correct export");
            });
            Equal("correct export", File.ReadAllText(path));
        }));
        test("ambiguous Windows trailing-dot space and stream paths fail closed before consent", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "source.x82");
            File.WriteAllText(path, "protected");
            foreach (var selected in new[] { path + ".", path + " ", path + ":stream" })
            {
                try
                {
                    AvaExportDestination.Choose(selected, [path], _ => true);
                    throw new Exception("Ambiguous Windows path acquired permission");
                }
                catch (InvalidDataException) { }
            }
            Equal("protected", File.ReadAllText(path));
        }));
        test("failed preparation and path-mismatched consent preserve all existing bytes", () => InDirectory(directory =>
        {
            var path = Path.Combine(directory, "existing.x82");
            var other = Path.Combine(directory, "other.x82");
            File.WriteAllText(path, "old"); File.WriteAllText(other, "other");
            var destination = AvaExportDestination.Choose(path, [], _ => true)!;
            try
            {
                destination.Save(path, temporary => { File.WriteAllText(temporary, "partial invalid output"); throw new InvalidDataException("invalid"); });
                throw new Exception("Invalid preparation succeeded");
            }
            catch (InvalidDataException) { }
            try
            {
                destination.Save(other, temporary => File.WriteAllText(temporary, "wrong target"));
                throw new Exception("Consent transferred to other path");
            }
            catch (InvalidDataException) { }
            Equal("old", File.ReadAllText(path)); Equal("other", File.ReadAllText(other));
            Equal(2, Directory.GetFiles(directory).Length);
        }));
    }

    private static AvaQuantityRun MeasuredRun()
    {
        const string catalog = """
            <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><GAEBInfo><Version>3.3</Version><VersDate>2021-05</VersDate><Date>2026-01-01</Date></GAEBInfo>
            <Award><DP>82</DP><BoQ ID="BoQ"><BoQInfo><Name>Test</Name><LblBoQ>Test</LblBoQ><Date>2026-01-01</Date><OutlCompl>AllTxt</OutlCompl>
            <BoQBkdn><Type>BoQLevel</Type><Length>2</Length><Num>Yes</Num></BoQBkdn><BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo>
            <BoQBody><BoQCtgy ID="Category" RNoPart="01"><LblTx><p><span>Category</span></p></LblTx><BoQBody><Itemlist><Item ID="Position" RNoPart="0010"><QU>m2</QU></Item></Itemlist></BoQBody></BoQCtgy></BoQBody>
            </BoQ></Award></GAEB>
            """;
        using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(catalog));
        var template = new AvaTemplate { LvCatalog = CatalogReaders.ReadX82(input, "source.x82") };
        var record = new AvaQuantityRecord(Guid.NewGuid(), "B0000001", "Position", "01.0010",
            "Position", "m2", "42", "", "", "", "", "", "", 5m);
        return new AvaQuantityRun(1, Guid.NewGuid(), DateTimeOffset.UtcNow, "Project", "", "all",
            TemplateJson.Serialize(template), [record]);
    }

    private static void SetCompression(string path, bool compressed)
    {
        var options = new System.Diagnostics.ProcessStartInfo("compact.exe") { UseShellExecute = false, CreateNoWindow = true };
        options.ArgumentList.Add(compressed ? "/C" : "/U");
        options.ArgumentList.Add("/Q");
        options.ArgumentList.Add(path);
        using var command = System.Diagnostics.Process.Start(options)!;
        command.WaitForExit();
        Equal(0, command.ExitCode);
        Equal(compressed, File.GetAttributes(path).HasFlag(FileAttributes.Compressed));
    }

    private static void ExpectRejected(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        catch (IOException) { return; }
        throw new Exception("Unsafe destination was accepted");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newName, string existingName, IntPtr reserved);

    private static AvaExportDestination? ChooseWithSource(string path, SourceStamp source, Func<string, bool> confirm) =>
        AvaExportDestination.Choose(path, [], confirm, source);

    private static void InDirectory(Action<string> action)
    {
        var directory = Path.Combine(Environment.GetEnvironmentVariable("TMPDIR")!, "export-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); } finally { Directory.Delete(directory, true); }
    }
    private static void InNetworkDirectory(string networkRoot, string localRoot, Action<string, string> action)
    {
        string name = "ava-export-test-" + Guid.NewGuid().ToString("N");
        string remote = Path.Combine(networkRoot, name), local = Path.Combine(localRoot, name);
        Directory.CreateDirectory(local);
        try
        {
            Equal(true, Directory.Exists(remote));
            action(remote, local);
        }
        finally { Directory.Delete(local, true); }
    }
    private static void Equal<T>(T expected, T actual) { if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}"); }
    private static void ExpectIo(Action action) { try { action(); } catch (IOException) { return; } throw new Exception("Expected IOException; destination was replaced"); }
}
