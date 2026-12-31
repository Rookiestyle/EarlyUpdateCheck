using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Serialization;
using KeePass.Util;
using KeePassLib;
using KeePassLib.Delegates;
using KeePassLib.Native;
using KeePassLib.Utility;
using PluginTools;
using PluginTranslation;

namespace EarlyUpdateCheck
{

  internal enum UpdateCheckType
  {
    NotRequired = 0,
    Required = 1,
    OnlyTranslations = 2,
  }

  internal enum UpdateCheckStatus
  {
    NotChecked,
    Checking,
    Checked,
    Error
  };

  internal static class PluginConfig
  {
    private static KeePass.App.Configuration.AceCustomConfig Config = KeePass.Program.Config.CustomConfig;
    internal static bool Active = true;
    internal static bool CheckSync = true;
    internal static bool OneClickUpdate = true;
    internal static bool DownloadActiveLanguage = true;
    internal static Version KeePass_2_61 = new Version(2, 61);

    private static List<PluginUpdateSerialized> m_lKnownPlugins = new List<PluginUpdateSerialized>();
    internal static List<PluginUpdateSerialized> KnownPluginVersions
    {
      get
      {
        if (m_lKnownPlugins.Count > 0) return m_lKnownPlugins;
        string sPluginsXML = Config.GetString("EarlyUpdateCheck.KnownPluginVersions", string.Empty);
        if (string.IsNullOrEmpty(sPluginsXML)) return m_lKnownPlugins;
        var bPluginsXML = Convert.FromBase64String(sPluginsXML);
        XmlSerializer serializer = new XmlSerializer(m_lKnownPlugins.GetType());
        using (var msPlugins = new MemoryStream(bPluginsXML))
        {
          XmlSerializer stream = new XmlSerializer(m_lKnownPlugins.GetType());
          try
          {
            m_lKnownPlugins = (List<PluginUpdateSerialized>)stream.Deserialize(msPlugins);
          }
          catch { }
        }
        return m_lKnownPlugins;
      }
    }
    internal static void SetKnownPluginVersions(List<PluginUpdate> lKnownPlugins)
    {
      m_lKnownPlugins.Clear();
      foreach (var pu in lKnownPlugins)
      {
        var dPlugin = new PluginUpdateSerialized();
        dPlugin.Title = pu.Title;
        dPlugin.VersionInstalledString = pu.VersionInstalled.ToString();
        dPlugin.VersionAvailableString = pu.VersionAvailable.ToString();
        dPlugin.URL = pu.URL;
        m_lKnownPlugins.Add(dPlugin);
      }
      try
      {
        XmlSerializer serializer = new XmlSerializer(m_lKnownPlugins.GetType());
        using (var writer = new MemoryStream())
        {
          serializer.Serialize(writer, m_lKnownPlugins);
          string sPluginsXML = Convert.ToBase64String(writer.ToArray());
          Config.SetString("EarlyUpdateCheck.KnownPluginVersions", sPluginsXML);
        }
      }
      catch (Exception ex) { }
    }

    //Check for initial download of ExternPluginUpdates.xml
    //
    internal static bool ExternalUpdateFileAskedForInitialDownload
    {
      get
      {
        return Config.GetBool("EarlyUpdateCheck.ExternalUpdateFileAskedForInitialDownload", false);
      }
      set
      {
        Config.SetBool("EarlyUpdateCheck.ExternalUpdateFileAskedForInitialDownload", value);
      }
    }
    internal static int RestoreMutexThreshold
    {
      get
      {
        int t = (int)Config.GetLong("EarlyUpdateCheck.RestoreMutexThreshold", 2000);
        Config.SetLong("EarlyUpdateCheck.RestoreMutexThreshold", t);
        return t;
      }
    }

    internal static bool KeePassUpdateActive
    {
      get
      {
        return Config.GetBool("EarlyUpdateCheck.KeePassUpdateActive", true);
      }
      set
      {
        Config.SetBool("EarlyUpdateCheck.KeePassUpdateActive", value);
      }
    }

    public static bool KeePassInstallTypeConfigured
    {
      get { return Config.GetString("EarlyUpdateCheck.KeePassInstallType", "Unknown") != "Unknown"; }
    }

    public static KeePass_Update.KeePassInstallType KeePassInstallType
    {
      get
      {
        string sType = Config.GetString("EarlyUpdateCheck.KeePassInstallType", "Unknown");
        KeePass_Update.KeePassInstallType kpit = KeePass_Update.KeePassInstallType.Portable;
        try { kpit = (KeePass_Update.KeePassInstallType)Enum.Parse(kpit.GetType(), sType); }
        catch { kpit = VerifyKeePassInstallType(); }
        return kpit;
      }
      set
      {
        Config.SetString("EarlyUpdateCheck.KeePassInstallType", value.ToString());
      }
    }

    public static KeePass_Update.KeePassInstallType VerifyKeePassInstallType()
    {
      //By default, KeePass-Setup.exe installs to Program Files\KeePass Password Safe 2 / Program Files (x86)\KeePass Password Safe 2
      //By default, KeePass.msi installs to Program Files\KeePass2x / Program Files (x86)\KeePass2x

      var lSpecialFolders = new System.Collections.Generic.List<string>();
      string sFolder = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
      if (!string.IsNullOrEmpty(sFolder)) lSpecialFolders.Add(sFolder);

      try
      {
        //Environment.SpecialFolder.ProgramFilesX86
        sFolder = Environment.GetFolderPath((Environment.SpecialFolder)42);
        if (!string.IsNullOrEmpty(sFolder)) lSpecialFolders.Add(sFolder);
      }
      catch { }

      sFolder = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
      if (!string.IsNullOrEmpty(sFolder)) lSpecialFolders.Add(sFolder);

      sFolder = KeePassLib.Utility.UrlUtil.GetFileDirectory(KeePass.Util.WinUtil.GetExecutable(), true, true);

      var lMsg = new System.Collections.Generic.List<string>();
      lMsg.AddRange(lSpecialFolders);
      lMsg.Add("KeePass path: " + sFolder);
      sFolder = sFolder.ToLowerInvariant();

      var result = KeePass_Update.KeePassInstallType.Portable;
      if (string.IsNullOrEmpty(lSpecialFolders.Find(x => sFolder.StartsWith(x.ToLowerInvariant())))) result = KeePass_Update.KeePassInstallType.Portable;
      else if (sFolder.Contains("keepass password safe 2")) result = KeePass_Update.KeePassInstallType.Setup;
      else if (sFolder.Contains("keepass2x")) result = KeePass_Update.KeePassInstallType.MSI;

      lMsg.Add(result.ToString());

      PluginDebug.AddInfo("Verify KeePass install type", 0, lMsg.ToArray());

      return result;
    }

    internal static void Read()
    {
      PluginConfig.Active = Config.GetBool("EarlyUpdateCheck.Active", PluginConfig.Active);
      PluginConfig.CheckSync = Config.GetBool("EarlyUpdateCheck.CheckSync", PluginConfig.CheckSync);
      PluginConfig.OneClickUpdate = Config.GetBool("EarlyUpdateCheck.OneClickUpdate", PluginConfig.OneClickUpdate);
      PluginConfig.DownloadActiveLanguage = Config.GetBool("EarlyUpdateCheck.DownloadActiveLanguage", PluginConfig.DownloadActiveLanguage);
    }

    internal static void Write()
    {
      Config.SetBool("EarlyUpdateCheck.Active", PluginConfig.Active);
      Config.SetBool("EarlyUpdateCheck.CheckSync", PluginConfig.CheckSync);
      Config.SetBool("EarlyUpdateCheck.OneClickUpdate", PluginConfig.OneClickUpdate);
      Config.SetBool("EarlyUpdateCheck.DownloadActiveLanguage", PluginConfig.DownloadActiveLanguage);
    }
  }

  internal static class FileCopier
  {
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation([In] ref SHFILEOPSTRUCT lpFileOp);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
      internal IntPtr hwnd;
      internal FILE_OP_TYPE wFunc;
      [MarshalAs(UnmanagedType.LPWStr)]
      internal string pFrom;
      [MarshalAs(UnmanagedType.LPWStr)]
      internal string pTo;
      internal FILE_OP_FLAGS fFlags;
      [MarshalAs(UnmanagedType.Bool)]
      internal bool fAnyOperationsAborted;
      internal IntPtr hNameMappings;
      [MarshalAs(UnmanagedType.LPWStr)]
      internal string lpszProgressTitle;
    }

    private enum FILE_OP_TYPE : uint
    {
      FO_MOVE = 0x0001,
      FO_COPY = 0x0002,
      FO_DELETE = 0x0003,
      FO_RENAME = 0x0004,
    }

    [Flags]
    private enum FILE_OP_FLAGS : ushort
    {
      FOF_MULTIDESTFILES = 0x0001,
      FOF_CONFIRMMOUSE = 0x0002,
      FOF_SILENT = 0x0004,
      FOF_RENAMEONCOLLISION = 0x0008,
      FOF_NOCONFIRMATION = 0x0010,
      FOF_WANTMAPPINGHANDLE = 0x0020,
      FOF_ALLOWUNDO = 0x0040,
      FOF_FILESONLY = 0x0080,
      FOF_SIMPLEPROGRESS = 0x0100,
      FOF_NOCONFIRMMKDIR = 0x0200,
      FOF_NOERRORUI = 0x0400,
      FOF_NOCOPYSECURITYATTRIBS = 0x0800,
      FOF_NORECURSION = 0x1000,
      FOF_NO_CONNECTED_ELEMENTS = 0x2000,
      FOF_WANTNUKEWARNING = 0x4000,
      FOF_NORECURSEREPARSE = 0x8000,
    }

    internal static bool DeleteOrMoveFilesNonShieldified(List<string> lFilesToDelete, List<string> lMessages)
    {
      if (lFilesToDelete.Count == 0) return true;
      //if (lMessages == null) lMessages = new List<string>();
      var lMsg = new List<string>();

      //dummy file name when move instead of delete is required
      //simply pverwrite this file over and over again if reuired
      string sTemp = PluginUpdateHandler.GetTempFolder() + "old_plugin.dmy";

      for (int i = lFilesToDelete.Count - 1; i >= 0; i--)
      {
        var sFile = lFilesToDelete[i];
        lMsg.Add("Delete file: " + sFile);
        try
        {
          File.Delete(sFile);
          lFilesToDelete.RemoveAt(i);
        }
        catch (Exception ex)
        {
          if (MoveNonShieldified(sFile, sTemp, lMsg))
            lFilesToDelete.RemoveAt(i);
          else
            lMsg.Add(ex.Message);
        }
      }
      if (lMessages != null) lMessages.AddRange(lMsg);

      return lFilesToDelete.Count == 0;
    }

    private static bool MoveNonShieldified(string sFile, string sTemp, List<string> lMsg)
    {
      //Try moving to %TEMP% first
      try
      {
        File.Delete(sTemp);
        File.Move(sFile, sTemp);
        return true;
      }
      catch 
      {
        lMsg.Add("Error moving: " + sFile + " - " + sTemp);
      }

      //Try renaming in current folder
      List<string> lNewFileNames = new List<string>();
      string sNewFileName = GetTempFilenameInCurrentFolder(lNewFileNames, sFile);

      try
      {
        File.Delete(sNewFileName);
        File.Move(sFile, sNewFileName);
        return true;
      }
      catch 
      {
        lMsg.Add("Error moving: " + sFile +" - " + sNewFileName);
      }
      return false;
    }

    private static bool MoveFilesToTemp_Internal(List<string> lFilesToDelete, List<string> lNewFileNames = null)
    {
      // 0 = success
      // -1 = aborted by user
      // other value = error

      string sTemp = string.Empty;
      string from = string.Empty;
      if (lNewFileNames != null && lFilesToDelete.Count != lNewFileNames.Count)
        return false;

      for (int i = 0; i < lFilesToDelete.Count; i++) {
        if (!File.Exists(lFilesToDelete[i])) continue;
        from += lFilesToDelete[i] + "\0";
        if (lNewFileNames != null)
          sTemp += lNewFileNames[i] + "\0";
      }
      from += "\0";
      if (string.IsNullOrEmpty(sTemp)) sTemp = PluginUpdateHandler.GetTempFolder() + "\0";
      sTemp += "\0";
      
      SHFILEOPSTRUCT lpFileOp = new SHFILEOPSTRUCT();
      lpFileOp.hwnd = IntPtr.Zero;
      lpFileOp.wFunc = FILE_OP_TYPE.FO_MOVE;
      lpFileOp.pFrom = from;
      lpFileOp.pTo = sTemp;
      lpFileOp.fFlags = FILE_OP_FLAGS.FOF_NOCONFIRMMKDIR | FILE_OP_FLAGS.FOF_NOCONFIRMATION | FILE_OP_FLAGS.FOF_ALLOWUNDO;
      if (lNewFileNames != null) lpFileOp.fFlags  |= FILE_OP_FLAGS.FOF_MULTIDESTFILES;
      lpFileOp.fAnyOperationsAborted = false;
      lpFileOp.hNameMappings = IntPtr.Zero;
      lpFileOp.lpszProgressTitle = string.Empty;

      int result = SHFileOperation(ref lpFileOp);
      if (result == 0 && lpFileOp.fAnyOperationsAborted) result = -1;
      PluginDebug.AddInfo("Move in UAC mode: " + result.ToString("X8"));

      RemoveNonExisting(lFilesToDelete);

      return lFilesToDelete.Count == 0;
    }

    private static void RemoveNonExisting(List<string> lFilesToDelete)
    {
      for (int i = lFilesToDelete.Count - 1; i >= 0; i--)
      {
        if (!File.Exists(lFilesToDelete[i])) lFilesToDelete.RemoveAt(i);
      }
    }

    internal static bool MoveFilesToTemp(List<string> lFilesToDelete)
    {
      if (lFilesToDelete.Count == 0) return true;
      if (NativeLib.IsUnix()) return false;
      var bResult = MoveFilesToTemp_Internal(lFilesToDelete);
      if (!bResult)
      {
        List<string> lNewFileNames = new List<string>();
        foreach (string file in lFilesToDelete)
        {
          GetTempFilenameInCurrentFolder(lNewFileNames, file); 
        }
        bResult = MoveFilesToTemp_Internal(lFilesToDelete, lNewFileNames);
      }
      return bResult;
    }

    private static string GetTempFilenameInCurrentFolder(List<string> lNewFileNames, string file)
    {
      var sFileWithoutExtension = UrlUtil.StripExtension(file);
      var sNewFileName = file;
      int iAttempt = 1;
      while (File.Exists(sNewFileName) || lNewFileNames.Contains(sNewFileName))
        sNewFileName = sFileWithoutExtension + iAttempt.ToString() + PluginUpdateHandler.BACKUP_SUFFIX;
      lNewFileNames.Add(sNewFileName);
      return sNewFileName;
    }

    internal static bool DeleteFiles(List<string> lFilesToDelete, bool bShowMessage = false)
    {
      // 0 = success
      // -1 = aborted by user
      // other value = error
      if (lFilesToDelete.Count == 0) return true;

      if (NativeLib.IsUnix()) return false;

      if (bShowMessage 
        && (Tools.AskYesNo(string.Format(PluginTranslate.TryUACDeleteOldPluginFiles, PluginTranslate.PluginName), PluginTranslate.PluginUpdateCaption) != DialogResult.Yes)) 
          return false;
      
      string from = string.Empty;
      foreach (string file in lFilesToDelete)
        from += file + "\0";
      from += "\0";

      SHFILEOPSTRUCT lpFileOp = new SHFILEOPSTRUCT();
      lpFileOp.hwnd = IntPtr.Zero;
      lpFileOp.wFunc = FILE_OP_TYPE.FO_DELETE;
      lpFileOp.pFrom = from;
      lpFileOp.pTo = "\0\0";
      lpFileOp.fFlags = FILE_OP_FLAGS.FOF_NOCONFIRMATION | FILE_OP_FLAGS.FOF_ALLOWUNDO;
      lpFileOp.fFlags |= FILE_OP_FLAGS.FOF_NOERRORUI;
      lpFileOp.fAnyOperationsAborted = false;
      lpFileOp.hNameMappings = IntPtr.Zero;
      lpFileOp.lpszProgressTitle = string.Empty;

      int result = SHFileOperation(ref lpFileOp);
      if (result == 0 && lpFileOp.fAnyOperationsAborted) result = -1;
      PluginDebug.AddInfo("Delete in UAC mode: " + result.ToString("X8"), 0, from.Replace("\0", ""));

      RemoveNonExisting(lFilesToDelete);
      return lFilesToDelete.Count == 0;
    }

    internal static bool CopyFiles(string from, string to)
    {
      bool success = false;
      if (NativeLib.IsUnix()) return false;
      from += "*\0\0";
      to += "\0\0";

      SHFILEOPSTRUCT lpFileOp = new SHFILEOPSTRUCT();
      lpFileOp.hwnd = IntPtr.Zero;
      lpFileOp.wFunc = FILE_OP_TYPE.FO_COPY;
      lpFileOp.pFrom = from;
      lpFileOp.pTo = to;
      lpFileOp.fFlags = FILE_OP_FLAGS.FOF_NOCONFIRMATION;
      lpFileOp.fAnyOperationsAborted = false;
      lpFileOp.hNameMappings = IntPtr.Zero;
      lpFileOp.lpszProgressTitle = string.Empty;

      int result = SHFileOperation(ref lpFileOp);
      if (result == 0)
        success = !lpFileOp.fAnyOperationsAborted;
      PluginDebug.AddInfo("Copy in UAC mode: " + result.ToString("X8") + " - " + success.ToString(), 0, from.Replace("\0", ""), to.Replace("\0", ""));
      return success;
    }
  }

  internal static class NativeMethods
  {
    [DllImport("kernel32")]
    internal static extern uint GetCurrentThreadId();

    internal delegate bool EnumWindowsProcedure(IntPtr windowHandle, IntPtr param);
    [DllImport("user32")]
    internal static extern bool EnumChildWindows(IntPtr windowHandle, EnumWindowsProcedure enumProc, IntPtr param);

    [DllImport("user32")]
    internal static extern bool EnumThreadWindows(uint threadId, EnumWindowsProcedure enumProc, IntPtr param);

    [DllImport("user32", EntryPoint = "GetClassNameW", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern int GetClassName(IntPtr windowHandle, System.Text.StringBuilder buffer, int bufferSize);

    [DllImport("user32", EntryPoint = "GetDlgCtrlID")]
    internal static extern int GetDialogControlId(IntPtr windowHandle);

    [DllImport("user32")]
    internal static extern uint SendMessage(IntPtr param, uint message, uint wParam, uint lParam);

    //Credits go to Falahati: https://github.com/falahati/UACHelper - file WinForm.cs
    internal static DialogResult ShieldifyNativeDialog(DialogResult button, KeePassLib.Delegates.GFunc<DialogResult> dialogShowCode)
    {
      var callingThreadId = NativeMethods.GetCurrentThreadId();
      var thread = new Thread(() =>
      {
        try
        {
          var found = false;
          while (!found)
          {
            Thread.Sleep(100);
            NativeMethods.EnumThreadWindows(callingThreadId, (wnd, param) =>
            {
              var buffer = new System.Text.StringBuilder(256);
              NativeMethods.GetClassName(wnd, buffer, buffer.Capacity);
              if (buffer.ToString() == @"#32770")
              {
                ShieldifyNativeDialog(button, wnd);
                found = true;
                return false;
              }
              return true;
            }, IntPtr.Zero);
          }
        }
        catch { }
      });
      thread.IsBackground = true;
      thread.Start();
      var result = dialogShowCode();
      thread.Abort();
      return result;
    }

    internal static bool ShieldifyNativeDialog(DialogResult button, IntPtr windowHandle)
    {
      int numberOfItems = 0;
      bool notFound = NativeMethods.EnumChildWindows(windowHandle, (wnd, param) =>
      {
        var buffer = new System.Text.StringBuilder(256);
        NativeMethods.GetClassName(wnd, buffer, buffer.Capacity);
        numberOfItems++;
        if (buffer.ToString().ToLower().Contains(@"button"))
        {
          if (NativeMethods.GetDialogControlId(wnd) == (int)button)
          {
            NativeMethods.SendMessage(wnd, 0x160C, 0, 0xFFFFFFFF);
            return false;
          }
        }
        else
        {
          if (ShieldifyNativeDialog(button, wnd))
          {
            return false;
          }
        }
        return true;
      }, IntPtr.Zero);

      return !notFound && numberOfItems > 0;
    }
  }
}
