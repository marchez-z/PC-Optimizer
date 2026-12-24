// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PCOptimizer
{
    /// A program that Task Scheduler starts at sign-in. Only shown, never changed: a task that is switched off also refuses
    /// to run when its own program starts it, which some do to open without a permission prompt, and nothing here can tell.
    public class TaskStartup : Tweak
    {
        static readonly Txt Only = new Txt("Started by Task Scheduler. Only shown here.", "Avviata dall'Utilità di pianificazione. Qui è solo mostrata.");
        public string Program;
        public TaskStartup() { Why = Only; }
        public bool Off;
        public override bool IsOn() { return Off; }
        public override string Current() { return Program; }
        public override string Blocked() { return Only.ToString(); }
        public override Dictionary<string, string> Capture() { return new Dictionary<string, string> { { "Off", Off.ToString() } }; }
        public override void Apply() { throw new NotSupportedException(Blocked()); }
        public override void Restore(Dictionary<string, string> saved) { throw new NotSupportedException(Blocked()); }
    }

    public static class SignInTasks
    {
        /// Never listed: what protects the PC, drives its hardware or keeps Edge up to date.
        static readonly Regex Hands = new Regex(@"defender|\bsecurity|\bdriver|battleye|faceit|\bvpn|firewall|edgeupdate|\\(nvidia|amd|intel|asus|asustek|msi|gigabyte|hp|dell|lenovo|acer)[ .\\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// One task as Windows describes it, or null when it is not a program of its own that starts at this user's sign-in.
        public static TaskStartup Read(string path, string xml, ICollection<string> me)
        {
            XElement task = XDocument.Parse(xml).Root;
            Func<XElement, string, XElement> child = (e, name) => e == null ? null : e.Elements().FirstOrDefault(c => c.Name.LocalName == name);
            Func<XElement, bool> enabled = e => { XElement v = child(e, "Enabled"); return v == null || (bool)v; };
            // Without a name the trigger is for everybody.
            Func<XElement, bool> mine = e => { XElement u = child(e, "UserId"); return u == null || me.Contains(u.Value.Trim()); };
            XElement triggers = child(task, "Triggers"), actions = child(task, "Actions");
            if (triggers == null || actions == null || !triggers.Elements().Any(t => t.Name.LocalName == "LogonTrigger" && enabled(t) && mine(t))) return null;
            foreach (XElement run in actions.Elements().Where(a => a.Name.LocalName == "Exec" && child(a, "Command") != null))
            {
                string program = Environment.ExpandEnvironmentVariables(child(run, "Command").Value.Trim().Trim('"')), what = path + " " + program;
                if (!Regex.IsMatch(program, @"^[A-Za-z]:\\") || !File.Exists(program)) continue;
                program = Path.GetFullPath(program);
                if (program.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase) || Hands.IsMatch(what) || Catalogue.Essential(what)) continue;
                // Some programs add the account's number to the name.
                string name = Regex.Replace(path.Substring(path.LastIndexOf('\\') + 1), @"[ _-]*(S-1-5-[\d-]+|\{?[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\}?)", "");
                if (name == "") name = Path.GetFileNameWithoutExtension(program);
                return new TaskStartup { Id = "startup|task|" + path, Section = Section.Startup, Title = new Txt(name, name), Program = program, Off = !enabled(child(task, "Settings")) };
            }
            return null;
        }

        static object Ask(object of, string what, BindingFlags how, params object[] with) { return of.GetType().InvokeMember(what, how, null, of, with); }

        /// Windows' own tasks are not looked at.
        static bool Skip(string folder) { return folder.Equals(@"\Microsoft\Windows", StringComparison.OrdinalIgnoreCase); }

        /// Only reads. Windows lists only the tasks this user may see.
        public static List<Tweak> All()
        {
            List<Tweak> found = new List<Tweak>();
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            {
                HashSet<string> me = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id.User.Value, id.Name, Environment.UserName };
                object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                try
                {
                    Ask(service, "Connect", BindingFlags.InvokeMethod);
                    Queue<object> next = new Queue<object>();
                    next.Enqueue(Ask(service, "GetFolder", BindingFlags.InvokeMethod, "\\"));
                    while (next.Count > 0)
                        try
                        {
                            object folder = next.Dequeue();
                            if (Skip((string)Ask(folder, "Path", BindingFlags.GetProperty))) continue;
                            foreach (object sub in (IEnumerable)Ask(folder, "GetFolders", BindingFlags.InvokeMethod, 0)) next.Enqueue(sub);
                            // 1: hidden ones too.
                            foreach (object task in (IEnumerable)Ask(folder, "GetTasks", BindingFlags.InvokeMethod, 1))
                                try { TaskStartup t = Read((string)Ask(task, "Path", BindingFlags.GetProperty), (string)Ask(task, "Xml", BindingFlags.GetProperty), me); if (t != null) found.Add(t); } catch (Exception) { }
                        }
                        catch (Exception) { } // one unreadable folder must not hide the others
                }
                finally { Marshal.ReleaseComObject(service); }
            }
            return found;
        }
    }
}
