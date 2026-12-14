using Picatron.Services;
using Picatron.ViewModels;

namespace Picatron.Tests;

public static class FolderToolTests
{
    [Test]
    public static void FoldersMoveAndCopyWithEverythingInside()
    {
        var root = Directory.CreateTempSubdirectory("picatron-folders-").FullName;
        try
        {
            var trip = Path.Combine(root, "Trip");
            Directory.CreateDirectory(Path.Combine(trip, "Day 1"));
            File.WriteAllBytes(Path.Combine(trip, "a.jpg"), [1]);
            File.WriteAllBytes(Path.Combine(trip, "Day 1", "b.jpg"), [2]);
            var photos = Path.Combine(root, "Photos");
            Directory.CreateDirectory(photos);

            Assert.True(FolderOperations.CheckMove(trip, trip) is not null, "not into itself");
            Assert.True(FolderOperations.CheckMove(photos, root) is not null, "already there");
            Assert.True(FolderOperations.CheckMove(trip, photos) is null, "can be moved");

            var copy = FolderOperations.Copy(trip, photos);
            Assert.True(File.Exists(Path.Combine(copy, "Day 1", "b.jpg")) && File.Exists(Path.Combine(trip, "a.jpg")), "copied with subfolders, original kept");

            // The name is taken now (the copy): the move gets a counter.
            var moved = FolderOperations.Move(trip, photos);
            Assert.Equal(Path.Combine(photos, "Trip (2)"), moved, "a taken name gets a counter");
            Assert.True(!Directory.Exists(trip) && File.Exists(Path.Combine(moved, "Day 1", "b.jpg")), "moved with subfolders");
            Assert.True(FolderOperations.CheckMove(photos, moved) is not null, "not into its own subfolder");
            Assert.Equal(Path.Combine(moved, "Day 1", "b.jpg"), FolderOperations.Rebase(Path.Combine(trip, "Day 1", "b.jpg"), trip, moved), "paths are rebased");
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public static void ComparingFoldersMarksNameContentAndSimilar()
    {
        var root = Directory.CreateTempSubdirectory("picatron-compare-").FullName;
        try
        {
            var a = Directory.CreateDirectory(Path.Combine(root, "A")).FullName;
            var b = Directory.CreateDirectory(Path.Combine(root, "B")).FullName;
            string Put(string dir, string name, byte[] bytes) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, bytes); return p; }
            var sameName1 = Put(a, "beach.jpg", [1, 2, 3]);
            var sameName2 = Put(b, "BEACH.jpg", [9, 9, 9, 9]);
            var identical1 = Put(a, "x.jpg", [5, 5, 5]);
            var identical2 = Put(b, "copy of x.jpg", [5, 5, 5]);
            var sameSizeOnly = Put(b, "other.jpg", [5, 5, 6]);
            var similar1 = Put(a, "small.jpg", [7]);
            var similar2 = Put(b, "large.jpg", [8, 8]);
            var alone = Put(a, "alone.jpg", [4, 4, 4, 4, 4]);

            var hashes = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase)
            {
                [similar1] = 0b1111, [similar2] = 0b1110, [alone] = ulong.MaxValue,
            };
            var r = FolderCompare.Compare([sameName1, identical1, similar1, alone], [sameName2, identical2, sameSizeOnly, similar2],
                byContent: true, p => hashes.GetValueOrDefault(p));

            Assert.True(r[sameName1] == CompareMatch.Name && r[sameName2] == CompareMatch.Name, "same name (ignoring case)");
            Assert.True(r[identical1] == CompareMatch.Content && r[identical2] == CompareMatch.Content, "identical bytes");
            Assert.True(!r.ContainsKey(sameSizeOnly), "same size but different bytes isn't a duplicate");
            Assert.True(r[similar1] == CompareMatch.Similar && r[similar2] == CompareMatch.Similar, "visually similar");
            Assert.True(!r.ContainsKey(alone), "a file only in A isn't marked");

            var namesOnly = FolderCompare.Compare([sameName1, identical1], [sameName2, identical2], byContent: false);
            Assert.True(namesOnly.Count == 2 && !namesOnly.ContainsKey(identical1), "names only when content is off");

            Assert.True(MainWindowViewModel.CheckCompare(a, a, true) is not null, "the same folder twice is refused");
            Assert.True(MainWindowViewModel.CheckCompare(root, a, true) is not null, "nested folders need subfolders off");
            Assert.True(MainWindowViewModel.CheckCompare(root, a, false) is null, "nested folders without subfolders");
            Assert.True(MainWindowViewModel.CheckCompare(a, b, true) is null, "two sibling folders");
        }
        finally { Directory.Delete(root, true); }
    }
}
