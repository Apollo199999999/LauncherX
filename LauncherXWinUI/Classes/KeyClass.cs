using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// Contains helper functions for dealing with keys
    /// </summary>
    public static class KeyClass
    {
        /// Note that KeycodeToChar and CharToKeycode are perfect inverses,
        /// and composing the 2 functions can be helpful in mapping both LShift and RShift to just Shift, for example
        /// See KeyComboViewer.xaml.cs for example usage

        /// <summary>
        /// Converts a key to a string
        /// </summary>
        /// <param name="key"></param>
        /// <returns></returns>
        public static string KeycodeToChar(Keys key)
        {

            switch (key)
            {
                case Keys.Add:
                    return "(Numpad) +";
                case Keys.Decimal:
                    return "(Numpad) .";
                case Keys.Divide:
                    return "(Numpad) /";
                case Keys.Multiply:
                    return "(Numpad) *";
                case Keys.OemBackslash:
                    return "\\";
                case Keys.OemCloseBrackets:
                    return "]";
                case Keys.OemMinus:
                    return "-";
                case Keys.OemOpenBrackets:
                    return "[";
                case Keys.OemPeriod:
                    return ".";
                case Keys.OemPipe:
                    return "|";
                case Keys.OemQuestion:
                    return "/";
                case Keys.OemQuotes:
                    return "\"";
                case Keys.OemSemicolon:
                    return ";";
                case Keys.Oemcomma:
                    return ",";
                case Keys.Oemplus:
                    return "+";
                case Keys.Oemtilde:
                    return "`";
                case Keys.Subtract:
                    return "(Numpad) -";
                case Keys.D0:
                    return "0";
                case Keys.D1:
                    return "1";
                case Keys.D2:
                    return "2";
                case Keys.D3:
                    return "3";
                case Keys.D4:
                    return "4";
                case Keys.D5:
                    return "5";
                case Keys.D6:
                    return "6";
                case Keys.D7:
                    return "7";
                case Keys.D8:
                    return "8";
                case Keys.D9:
                    return "9";
                case Keys.Space:
                    return "Space";
                case Keys.Menu:
                    return "Alt";
                case Keys.LMenu:
                    return "Alt";
                case Keys.RMenu:
                    return "Alt";
                case Keys.ShiftKey:
                    return "Shift";
                case Keys.LShiftKey:
                    return "Shift";
                case Keys.RShiftKey:
                    return "Shift";
                case Keys.ControlKey:
                    return "Ctrl";
                case Keys.LControlKey:
                    return "Ctrl";
                case Keys.RControlKey:
                    return "Ctrl";
                case Keys.LWin:
                    return "Win";
                case Keys.RWin:
                    return "Win";
                default:
                    return key.ToString();
            }
        }

        /// <summary>
        /// Converts a string back to a key
        /// </summary>
        /// <param name="key"></param>
        /// <returns></returns>
        public static Keys CharToKeycode(string key)
        {

            switch (key)
            {
                case "(Numpad) +":
                    return Keys.Add;
                case "(Numpad) .":
                    return Keys.Decimal;
                case "(Numpad) /":
                    return Keys.Divide;
                case "(Numpad) *":
                    return Keys.Multiply;
                case "\\":
                    return Keys.OemBackslash;
                case "]":
                    return Keys.OemCloseBrackets;
                case "-":
                    return Keys.OemMinus;
                case "[":
                    return Keys.OemOpenBrackets;
                case ".":
                    return Keys.OemPeriod;
                case "|":
                    return Keys.OemPipe;
                case "/":
                    return Keys.OemQuestion;
                case "\"":
                    return Keys.OemQuotes;
                case ";":
                    return Keys.OemSemicolon;
                case ",":
                    return Keys.Oemcomma;
                case "+":
                    return Keys.Oemplus;
                case "`":
                    return Keys.Oemtilde;
                case "(Numpad) -":
                    return Keys.Subtract;
                case "0":
                    return Keys.D0;
                case "1":
                    return Keys.D1;
                case "2":
                    return Keys.D2;
                case "3":
                    return Keys.D3;
                case "4":
                    return Keys.D4;
                case "5":
                    return Keys.D5;
                case "6":
                    return Keys.D6;
                case "7":
                    return Keys.D7;
                case "8":
                    return Keys.D8;
                case "9":
                    return Keys.D9;
                case "Space":
                    return Keys.Space;
                case "Alt":
                    return Keys.Menu;
                case "Shift":
                    return Keys.ShiftKey;
                case "Ctrl":
                    return Keys.ControlKey;
                case "Win":
                    return Keys.LWin;

                default:
                    return (Keys)Enum.Parse(typeof(Keys), key);
            }
        }

        /// <summary>
        /// Function that registers a hot key from a list of keys
        /// This function assumes that the list of keys passed in is a valid key combo
        /// </summary>
        /// <param name="KeysList">List of System.Windows.Forms.Keys containing the key combination</param>
        /// <param name="hotKeyHook">Instance of a HotKeyHook class</param>
        /// <returns>Boolean whether the HotKey was successfully registered</returns>
        public static bool TryRegisterHotKeyFromList(List<Keys> KeysList, HotKeyHook hotKeyHook)
        {
            // Guard against an empty/null list — Last() used to throw InvalidOperationException.
            if (KeysList == null || KeysList.Count == 0)
            {
                return false;
            }

            // Empty list of ModifierKeys (Win, Shift, Alt, Ctrl)
            // ModifierKeys enum comes from HotKeyHook class
            List<ModifierKeys> modifierKeysList = new List<ModifierKeys>();
            modifierKeysList.Clear();
            modifierKeysList.Add(ModifierKeys.None);
            modifierKeysList.Add(ModifierKeys.None);
            modifierKeysList.Add(ModifierKeys.None);
            modifierKeysList.Add(ModifierKeys.None);

            // Obtain the last key in the key combo, which is not a modifier key
            Keys lastKey = KeysList.Last();

            for (int i = 0; i < KeysList.Count(); i++)
            {
                // Recognise BOTH sides of each modifier: raw keyboard capture yields
                // LShiftKey/RShiftKey etc., which previously fell through as the "final key",
                // producing nonsense registrations like "Shift+LShiftKey".
                if (KeysList[i] == Keys.LWin || KeysList[i] == Keys.RWin)
                {
                    modifierKeysList.RemoveAt(i % modifierKeysList.Count);
                    modifierKeysList.Insert(i % modifierKeysList.Count, ModifierKeys.Win);
                }
                else if (KeysList[i] == Keys.ShiftKey || KeysList[i] == Keys.LShiftKey || KeysList[i] == Keys.RShiftKey)
                {
                    modifierKeysList.RemoveAt(i % modifierKeysList.Count);
                    modifierKeysList.Insert(i % modifierKeysList.Count, ModifierKeys.Shift);
                }
                else if (KeysList[i] == Keys.Menu || KeysList[i] == Keys.LMenu || KeysList[i] == Keys.RMenu)
                {
                    modifierKeysList.RemoveAt(i % modifierKeysList.Count);
                    modifierKeysList.Insert(i % modifierKeysList.Count, ModifierKeys.Alt);
                }
                else if (KeysList[i] == Keys.ControlKey || KeysList[i] == Keys.LControlKey || KeysList[i] == Keys.RControlKey)
                {
                    modifierKeysList.RemoveAt(i % modifierKeysList.Count);
                    modifierKeysList.Insert(i % modifierKeysList.Count, ModifierKeys.Control);
                }
            }

            hotKeyHook.UnregisterHotKey();

            switch (KeysList.Count())
            {
                case 1:
                    // A single non-modifier key with no modifiers is not a valid global hotkey;
                    // a single modifier-only combo can't trigger either.
                    return false;
                case 2:
                    return hotKeyHook.RegisterHotKey(modifierKeysList[0], lastKey);
                case 3:
                    return hotKeyHook.RegisterHotKey(modifierKeysList[0] | modifierKeysList[1], lastKey);
                case 4:
                    return hotKeyHook.RegisterHotKey(modifierKeysList[0] | modifierKeysList[1] | modifierKeysList[2], lastKey);
                default:
                    return hotKeyHook.RegisterHotKey(modifierKeysList[0] | modifierKeysList[1] | modifierKeysList[2] | modifierKeysList[3], lastKey);
            }
        }

        /// <summary>
        /// Function that converts a string containing a key combination, e.g. "Ctrl L", to a list of System.Windows.Forms.Keys,
        /// assuming that individual keys in the string are space separated.
        /// Inverse of KeysListToString().
        /// </summary>
        /// <param name="KeysString">String to convert, e.g. "Ctrl L"</param>
        /// <returns>A list of System.Windows.Forms.Keys</returns>
        public static List<Keys> StringToKeysList(string KeysString)
        {
            List<Keys> keysList = new List<Keys>();

            // RemoveEmptyEntries: double spaces in a stored combo ("Ctrl  L") used to produce an
            // empty token that made CharToKeycode throw inside Enum.Parse.
            foreach (string key in KeysString.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                keysList.Add(CharToKeycode(key));
            }

            return keysList;
        }

        /// <summary>
        /// Function that converts a list of System.Windows.Forms.Keys to a string containing a key combination, e.g. "Ctrl L",
        /// with individual keys in the output string space separated.
        /// Inverse of KeysListToString().
        /// </summary>
        /// <param name="keysList">List of keys to convert</param>
        /// <returns>Output string</returns>
        public static string KeysListToString(List<Keys> keysList)
        {
            string newKeyCombo = "";
            foreach (Keys key in keysList)
            {
                newKeyCombo += KeycodeToChar(key);
                newKeyCombo += " ";
            }
            return newKeyCombo.Trim();
        }
    }
}
