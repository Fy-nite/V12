using System;
using Contract.Compiler.StandardLibrary;
using ObjektRT.Core.Attributes;
using V12.Basic.Components.Origami;
using V12.Core.Core.Interfaces;

namespace V12.Bindings
{
    /// <summary>
    /// Origami file dialog bindings. Callable from Contract as
    /// <c>V12.FileDialog.Open(id, 0, "", ".txt", "Text files")</c>.
    ///
    /// Filters are extension suffixes (Origami matches them with EndsWith),
    /// not globs: pass <c>".txt"</c>, not <c>"*.txt"</c>.
    ///
    /// The id refers to an element carrying a
    /// <c>V12.Basic.Components.Origami.FileDialogComponent</c> inside a UI
    /// canvas. Attach one with <c>V12.Components.AddComponent(id, "FileDialog")</c>.
    /// The dialog completes asynchronously: poll <see cref="IsOpen"/> and read
    /// <see cref="Result"/>, or configure the component's named action from C#.
    ///
    /// Modes match <c>Prowl.OrigamiUI.FileDialogMode</c>: 0 open, 1 save,
    /// 2 select folder.
    /// </summary>
    [ClassBinding("V12.FileDialog")]
    public static class V12FileDialog
    {
        /// <summary>Configure and open the dialog on an element's FileDialog component.</summary>
        [MethodBinding]
        public static bool Open(long elementId, int mode, string startPath, string filtersCsv, string filterLabelsCsv)
        {
            var dialog = Find(elementId);
            if (dialog == null) return false;

            Apply(dialog, mode, startPath, filtersCsv, filterLabelsCsv);
            dialog.Open();
            return true;
        }

        /// <summary>Open the dialog with its current configuration.</summary>
        [MethodBinding]
        public static bool Show(long elementId)
        {
            var dialog = Find(elementId);
            if (dialog == null) return false;
            dialog.Open();
            return true;
        }

        /// <summary>Close the dialog as a cancel.</summary>
        [MethodBinding]
        public static bool Cancel(long elementId)
        {
            var dialog = Find(elementId);
            if (dialog == null) return false;
            dialog.Cancel();
            return true;
        }

        /// <summary>Whether the dialog is open or waiting to complete.</summary>
        [MethodBinding]
        public static bool IsOpen(long elementId)
            => Find(elementId)?.IsOpen ?? false;

        /// <summary>Chosen path from the last completion, or "" when cancelled / not run.</summary>
        [MethodBinding]
        public static string Result(long elementId)
            => Find(elementId)?.Result ?? "";

        /// <summary>Configure the dialog without opening it.</summary>
        [MethodBinding]
        public static bool Configure(long elementId, int mode, string startPath, string filtersCsv, string filterLabelsCsv)
        {
            var dialog = Find(elementId);
            if (dialog == null) return false;
            Apply(dialog, mode, startPath, filtersCsv, filterLabelsCsv);
            return true;
        }

        /// <summary>Draw the browser inline in the element rect instead of as a modal.</summary>
        [MethodBinding]
        public static bool SetInline(long elementId, bool inline, float width, float height)
        {
            var dialog = Find(elementId);
            if (dialog == null) return false;
            dialog.Inline = inline;
            if (width > 0f) dialog.Width = width;
            if (height > 0f) dialog.Height = height;
            return true;
        }

        /// <summary>Add a FileDialog component to the element when it has none.</summary>
        [MethodBinding]
        public static bool Attach(long elementId)
        {
            var element = V12World.FindElement(elementId);
            if (element == null) return false;
            if (element.GetComponent<FileDialogComponent>() == null)
                element.AddComponent(new FileDialogComponent());
            return true;
        }

        private static FileDialogComponent? Find(long elementId)
            => V12World.FindElement(elementId)?.GetComponent<FileDialogComponent>();

        private static void Apply(FileDialogComponent dialog, int mode, string startPath, string filtersCsv, string filterLabelsCsv)
        {
            dialog.Mode = mode switch
            {
                1 => FileDialogMode.Save,
                2 => FileDialogMode.SelectFolder,
                _ => FileDialogMode.Open,
            };
            dialog.StartPath = startPath ?? string.Empty;
            dialog.Filters = SplitList(filtersCsv);
            dialog.FilterLabels = SplitList(filterLabelsCsv);
        }

        private static List<string> SplitList(string csv)
        {
            var parts = new List<string>();
            if (string.IsNullOrWhiteSpace(csv)) return parts;

            foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                parts.Add(part);
            return parts;
        }
    }
}
