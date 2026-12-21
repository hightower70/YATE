using System.IO;
using System.Text;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.NanoSD;

/// <summary>
/// NanoSD Card onboard CPU emulator class. Emulates the Arduino co-processor that serves
/// file system requests from the TVC through the multiplatform file provider.
/// </summary>
internal sealed class ArduinoCPU : IPortableTvcState
{
    #region · Constants ·

    private const int BufferLength = 128;
    private const int GETDATA_SIZE = 64;

    private const string FirmwareVersionString = "NanoSD Arduino fw v0.31";

    #endregion

    #region · Types ·

    private enum COMMANDS : byte
    {
        OPEN = 0,
        CLOSE,
        CHDIR,
        LIST,
        ACK_LIST,
        GETDATA,
        FINFO,
        GETCDIR,
        BANKTO0,
        BANKTO1,
        CREATE,
        PUTDATA,
        CLOSEWRITE,
        GETPARAMETER,
        SETPARAMETER,
        MKDIR,
        RMDIR,
        DELETE,
        CDPINCHANGE_DETECTED,
        NONE = 255
    }

    private enum STATUS : byte
    {
        OK = 0,
        OPEN_OK,
        DATA_NOT_READY_YET = 0x80,
        WAITING_FOR_INPUT,
        FILE_NOT_FOUND,
        END_OF_FILE,
        END_OF_LIST,
        FILE_NOT_OPEN,
        CARD_NOT_READY,
        READ_OUT_OF_SYNC,
        BUFFER_OVERRUN,
        BUFFER_UNDERRUN,
        CLOSE_OK,
        CLOSE_FAILED,
        CHDIR_OK,
        CHDIR_FAILED,
        BANK_SELECT_DONE,
        CREATE_OK,
        CREATE_FAILED,
        DATA_RECEIVED,
        DATA_FAILED_TO_RECEIVE,
        MKDIR_OK,
        MKDIR_FAILED,
        RMDIR_OK,
        RMDIR_FAILED,
        DELETE_OK,
        DELETE_FAILED,
        INVALID_PARAMETER_ID,
        PARAMETER_SET,
        STATUS_NO_SD = 0xFF
    }

    private enum PARAMETERS : byte
    {
        PARAM_MENU_STATUS = 0,
        PARAM_DEFAULT_SORT,
        PARAM_SD_STATE,
        PARAM_NANO_VERSION
    }

    private enum FILETYPE : byte
    {
        DIRECTORY = 0,
        PLAINFILE
    }

    #endregion

    #region · Data members ·

    private readonly NanoSDCard m_parent;

    private STATUS m_status;

    private readonly byte[] m_output_buffer;
    private int m_output_pos;
    private int m_output_length;

    private byte m_pending_command;
    private readonly byte[] m_input_buffer;
    private int m_input_pos;

    private string m_current_dir;
    private IReadOnlyList<ExpansionFileSystemEntry>? m_directory;
    private int m_directory_index;

    // Tracks host-side file system changes. The NanoSD firmware parameter plumbing reserves this
    // flag (the WPF original sets/clears it identically) but does not yet surface it to the TVC;
    // kept wired to the directory watcher for behavioural parity.
#pragma warning disable CS0414
    private bool m_file_system_changed;
#pragma warning restore CS0414
    private string? m_current_changed_file;

    private BinaryReader? m_file_read;
    private BinaryWriter? m_file_write;
    private Stream? m_file_write_stream; // BinaryWriter.BaseStream would flush it

    private int m_bytes_written;
    private byte m_write_file_type;

    #endregion

    #region · Constructor ·

    public ArduinoCPU(NanoSDCard parent)
    {
        m_parent = parent;

        m_output_buffer = new byte[BufferLength];
        m_output_pos = 0;
        m_output_length = 0;

        m_input_buffer = new byte[BufferLength];
        m_input_pos = -1;

        m_current_dir = "/";

        m_file_system_changed = false;
    }

    #endregion

    public void PowerOn()
    {
        m_file_read?.Close();
        m_file_read = null;
        m_file_write?.Close();
        m_file_write = null;
        m_directory = null;
        m_current_dir = "/";
        SetStatus(STATUS.OK);
        ResetInputBuffer();
        ResetOutputBuffer();
    }

    /// <summary>What the watcher of the host folder has seen is left out, as the TVC cannot ask for it.</summary>
    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref m_status);
        archive.Sync(m_output_buffer);
        archive.Sync(ref m_output_pos, -1, BufferLength);
        archive.Sync(ref m_output_length, 0, BufferLength);
        archive.Sync(ref m_pending_command);
        archive.Sync(m_input_buffer);
        archive.Sync(ref m_input_pos, -1, BufferLength - 1);
        m_current_dir = archive.Sync(m_current_dir);
        bool has_directory = archive.Sync(m_directory is not null);
        if (has_directory)
        {
            m_directory = RecordedFileSystem.SyncEntries(archive, m_directory ?? []);
        }
        else
        {
            m_directory = null;
        }

        archive.Sync(ref m_directory_index, 0, int.MaxValue);
        archive.Sync(ref m_bytes_written);
        archive.Sync(ref m_write_file_type);
        Stream? file_read = m_parent.FileSystem.SyncStream(archive, m_file_read?.BaseStream);
        m_file_write_stream = m_parent.FileSystem.SyncStream(archive, m_file_write is null ? null : m_file_write_stream);
        if (archive.IsLoading)
        {
            m_file_read = file_read is null ? null : new BinaryReader(file_read);
            m_file_write = m_file_write_stream is null ? null : new BinaryWriter(m_file_write_stream);
        }
    }

    #region · Host communication functions ·

    /// <summary>
    /// Reads a byte from the Arduino CPU.
    /// </summary>
    public byte ReadByte()
    {
        if ((((byte)m_status) & 0x80) != 0)
        {
            return (byte)m_status;
        }

        if (m_output_pos == -1)
        {
            m_output_pos = 0;
            return (byte)m_status;
        }

        if (m_output_pos < m_output_length)
        {
            return m_output_buffer[m_output_pos++];
        }

        return (byte)STATUS.BUFFER_UNDERRUN;
    }

    /// <summary>
    /// Writes a byte to the Arduino CPU.
    /// </summary>
    public void WriteByte(byte in_byte)
    {
        // store input data
        if (m_input_pos == -1)
        {
            m_pending_command = in_byte;
            m_input_pos = 0;
            m_status = STATUS.DATA_NOT_READY_YET;
            ResetOutputBuffer();
        }
        else
        {
            m_input_buffer[m_input_pos] = in_byte;
            if (m_input_pos < BufferLength - 1)
            {
                m_input_pos++;
            }
        }

        if (FilesystemIsReady())
        {
            // process command bytes
            switch ((COMMANDS)m_pending_command)
            {
                case COMMANDS.OPEN:
                    CmdOpen();
                    break;

                case COMMANDS.CLOSE:
                    CmdClose();
                    break;

                case COMMANDS.GETDATA:
                    CmdGetData();
                    break;

                case COMMANDS.LIST:
                    CmdListFirst();
                    break;

                case COMMANDS.ACK_LIST:
                    CmdListNext();
                    break;

                case COMMANDS.CHDIR:
                    CmdChDir();
                    break;

                case COMMANDS.FINFO:
                    CmdFileInfo();
                    break;

                case COMMANDS.GETCDIR:
                    CmdGetCDir();
                    break;

                case COMMANDS.BANKTO0:
                    CmdBankSelect(0);
                    break;

                case COMMANDS.BANKTO1:
                    CmdBankSelect(1);
                    break;

                case COMMANDS.CREATE:
                    CmdCreate();
                    break;

                case COMMANDS.PUTDATA:
                    CmdPutData();
                    break;

                case COMMANDS.CLOSEWRITE:
                    CmdCloseForWrite();
                    break;

                case COMMANDS.GETPARAMETER:
                    CmdGetParameter();
                    break;

                case COMMANDS.SETPARAMETER:
                    CmdSetParameter();
                    break;

                case COMMANDS.MKDIR:
                    CmdMkDir();
                    break;

                case COMMANDS.RMDIR:
                    CmdRmDir();
                    break;

                case COMMANDS.DELETE:
                    CmdDelete();
                    break;

                default:
                    ResetInputBuffer();
                    break;
            }
        }
        else
        {
            switch ((COMMANDS)m_pending_command)
            {
                case COMMANDS.GETPARAMETER:
                    CmdGetParameter();
                    break;

                default:
                    SetStatus(STATUS.STATUS_NO_SD);
                    ResetInputBuffer();
                    break;
            }
        }
    }

    #endregion

    #region · Arduino CPU Commands ·

    /// <summary>
    /// Command: opens file for read.
    /// </summary>
    private void CmdOpen()
    {
        SetStatus(STATUS.WAITING_FOR_INPUT);

        if (m_input_pos < 1)
        {
            // close file if already opened
            if (m_file_read != null)
            {
                m_file_read.Close();
                m_file_read = null;
            }

            return;
        }

        // check end of filename
        if (m_input_buffer[m_input_pos - 1] == 0)
        {
            SetStatus(STATUS.DATA_NOT_READY_YET);

            string full_file_name;

            // if no file name specified
            if (m_input_buffer[0] == 0)
            {
                // get the first CAS file
                full_file_name = string.Empty;
                foreach (ExpansionFileSystemEntry entry in EnumerateFolder(GetAbsoluteFolderPath()))
                {
                    if (!entry.IsDirectory && string.Compare(Path.GetExtension(entry.Name), ".cas", true) == 0)
                    {
                        full_file_name = entry.FullPath;
                        break;
                    }
                }
            }
            else
            {
                full_file_name = GetParameterAbsoluteFilePath();

                // Add cas if there is no extension
                if (!m_parent.FileSystem.FileExists(full_file_name) && Path.GetExtension(full_file_name).Length == 0)
                {
                    full_file_name = GetAbsoluteFilePath(GetParameter() + ".CAS");
                }
            }

            if (m_parent.FileSystem.FileExists(full_file_name))
            {
                m_file_read = new BinaryReader(m_parent.FileSystem.OpenFile(full_file_name, FileMode.Open, FileAccess.Read, FileShare.Read));

                if (string.Compare(Path.GetExtension(full_file_name), ".CAS", true) == 0)
                {
                    m_file_read.BaseStream.Seek(128, SeekOrigin.Begin);
                }

                // return file name
                string file_name = GetShortName(full_file_name);

                StoreByte((byte)file_name.Length);
                for (int i = 0; i < file_name.Length; i++)
                {
                    StoreByte((byte)file_name[i]);
                }

                // get length
                long length = m_file_read.BaseStream.Length - m_file_read.BaseStream.Position;

                StoreByte((byte)(length & 0xff));
                StoreByte((byte)((length >> 8) & 0xff));
                StoreByte((byte)((length >> 16) & 0xff));
                StoreByte((byte)((length >> 24) & 0xff));

                SendOutputBuffer(STATUS.OPEN_OK);
            }
            else
            {
                SetStatus(STATUS.FILE_NOT_FOUND);
            }

            ResetInputBuffer();
        }
    }

    /// <summary>
    /// Command: read data from the opened read file.
    /// </summary>
    private void CmdGetData()
    {
        if (m_file_read == null)
        {
            SetStatus(STATUS.FILE_NOT_OPEN);
            ResetInputBuffer();
            return;
        }

        byte[] buffer = m_file_read.ReadBytes(GETDATA_SIZE);

        StoreByte((byte)buffer.Length);

        for (int i = 0; i < buffer.Length; i++)
        {
            StoreByte(buffer[i]);
        }

        if (buffer.Length == 0)
        {
            SendOutputBuffer(STATUS.END_OF_FILE);
        }
        else
        {
            SendOutputBuffer(STATUS.OK);
        }

        ResetInputBuffer();
    }

    /// <summary>
    /// Command: close read file.
    /// </summary>
    private void CmdClose()
    {
        if (m_file_read != null)
        {
            m_file_read.Close();
            m_file_read = null;
        }

        ResetInputBuffer();

        SetStatus(STATUS.CLOSE_OK);
    }

    /// <summary>
    /// Command: creates file for write.
    /// </summary>
    private void CmdCreate()
    {
        SetStatus(STATUS.WAITING_FOR_INPUT);

        if (m_input_pos < 1)
        {
            if (m_file_write != null)
            {
                m_file_write.Close();
                m_file_write = null;

                return;
            }
        }

        int expected_length = 1 + m_input_buffer[0] + 1; // file name length + file name + file type
        if (m_input_pos < expected_length)
        {
            return;
        }

        m_write_file_type = m_input_buffer[m_input_buffer[0] + 1];

        string file_name = Encoding.ASCII.GetString(m_input_buffer, 1, m_input_buffer[0]);

        // default name if no file name specified
        if (file_name.Length == 0)
        {
            file_name = "NONAME.CAS";
        }

        // add extension if not specified
        string ext = Path.GetExtension(file_name);
        if (string.IsNullOrEmpty(ext))
        {
            file_name += ".CAS";
        }
        else
        {
            if (string.Compare(ext, ".CAS", true) != 0)
            {
                m_write_file_type = 0;
            }
        }

        string absolute_file_name = GetAbsoluteFilePath(file_name);

        // create file
        m_current_changed_file = absolute_file_name;
        m_file_write = null;
        try
        {
            m_file_write_stream = m_parent.FileSystem.OpenFile(absolute_file_name, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            m_file_write = new BinaryWriter(m_file_write_stream);
        }
        catch (IOException)
        {
            // an impossible name, or a file that cannot be written
        }

        m_current_changed_file = null;
        if (m_file_write != null)
        {
            m_bytes_written = 0;

            // Write CAS header
            if ((m_write_file_type == 0x01) || (m_write_file_type == 0x11))
            {
                m_file_write.Write(m_write_file_type);

                for (int i = 1; i < 128; i++)
                {
                    m_file_write.Write((byte)0x00);
                }

                m_bytes_written += 128;
            }

            SetStatus(STATUS.CREATE_OK);
        }
        else
        {
            SetStatus(STATUS.CREATE_FAILED);
        }

        ResetInputBuffer();
        ResetOutputBuffer();
    }

    /// <summary>
    /// Command: write data to the write opened file.
    /// </summary>
    private void CmdPutData()
    {
        SetStatus(STATUS.WAITING_FOR_INPUT);

        if (m_input_pos < 1)
        {
            return;
        }

        int expected_length = m_input_buffer[0] + 1; // data packet length + data packet
        if (m_input_pos < expected_length)
        {
            return;
        }

        int bytes_to_write = m_input_buffer[0];

        if (m_file_write == null)
        {
            SetStatus(STATUS.DATA_FAILED_TO_RECEIVE);
        }
        else
        {
            try
            {
                m_file_write.Write(m_input_buffer, 1, bytes_to_write);

                m_bytes_written += bytes_to_write;

                SetStatus(STATUS.DATA_RECEIVED);
            }
            catch
            {
                SetStatus(STATUS.DATA_FAILED_TO_RECEIVE);
            }
        }

        ResetInputBuffer();
        ResetOutputBuffer();
    }

    /// <summary>
    /// Command: close write opened file.
    /// </summary>
    private void CmdCloseForWrite()
    {
        if (m_file_write == null)
        {
            SetStatus(STATUS.CLOSE_FAILED);
            ResetInputBuffer();
            ResetOutputBuffer();
            return;
        }

        // Update CAS header
        if ((m_write_file_type == 0x01) || (m_write_file_type == 0x11))
        {
            int lastBlock = m_bytes_written % 128;

            m_file_write.Seek(2, SeekOrigin.Begin);
            m_file_write.Write((byte)((m_bytes_written / 128) % 256));
            m_file_write.Write((byte)((m_bytes_written / 128) / 256));
            m_file_write.Write((byte)(lastBlock));
        }

        m_file_write.Close();
        m_file_write = null;

        SetStatus(STATUS.CLOSE_OK);

        ResetInputBuffer();
        ResetOutputBuffer();
    }

    /// <summary>
    /// Command: get parameter.
    /// </summary>
    private void CmdGetParameter()
    {
        if (m_input_pos < 1)
        {
            return;
        }

        byte param = m_input_buffer[0];
        switch ((PARAMETERS)param)
        {
            case PARAMETERS.PARAM_MENU_STATUS:
                StoreByte(1);
                StoreByte((byte)((m_parent.MenuStatus) ? 1 : 0));
                SendOutputBuffer(STATUS.OK);
                break;

            case PARAMETERS.PARAM_DEFAULT_SORT:
                StoreByte(1); // byte
                StoreByte((byte)m_parent.SortMode);
                SendOutputBuffer(STATUS.OK);
                break;

            case PARAMETERS.PARAM_SD_STATE:
                StoreByte(1); // byte
                StoreByte((byte)((FilesystemIsReady()) ? 1 : 0));
                SendOutputBuffer(STATUS.OK);
                m_file_system_changed = false;
                break;

            case PARAMETERS.PARAM_NANO_VERSION:
                StoreByte(3); // string
                for (int i = 0; i < FirmwareVersionString.Length; i++)
                {
                    StoreByte((byte)FirmwareVersionString[i]);
                }

                StoreByte(0);
                SendOutputBuffer(STATUS.OK);
                break;

            default:
                SetStatus(STATUS.INVALID_PARAMETER_ID);
                break;
        }

        ResetInputBuffer();
    }

    /// <summary>
    /// Command: set parameter.
    /// </summary>
    private void CmdSetParameter()
    {
        if (m_input_pos < 2)
        {
            return;
        }

        byte param = m_input_buffer[0];
        switch ((PARAMETERS)param)
        {
            case PARAMETERS.PARAM_MENU_STATUS:
                m_parent.MenuStatus = (m_input_buffer[1] != 0);
                SetStatus(STATUS.PARAMETER_SET);
                m_parent.StoreSettings();
                break;

            case PARAMETERS.PARAM_DEFAULT_SORT:
                m_parent.SortMode = m_input_buffer[1];
                SetStatus(STATUS.PARAMETER_SET);
                m_parent.StoreSettings();
                break;

            default:
                SetStatus(STATUS.INVALID_PARAMETER_ID);
                break;
        }

        ResetInputBuffer();
    }

    /// <summary>
    /// Command: get current directory.
    /// </summary>
    private void CmdGetCDir()
    {
        StoreByte((byte)m_current_dir.Length);
        for (int i = 0; i < m_current_dir.Length; i++)
        {
            StoreByte((byte)char.ToUpper(m_current_dir[i]));
        }

        SendOutputBuffer(STATUS.OK);

        ResetInputBuffer();
    }

    /// <summary>
    /// Command: bank select.
    /// </summary>
    private void CmdBankSelect(int in_bank)
    {
        m_parent.SetMemoryPage(in_bank == 0 ? 0 : 1);

        SetStatus(STATUS.BANK_SELECT_DONE);

        ResetInputBuffer();
    }

    /// <summary>
    /// Command: list first directory entry.
    /// </summary>
    private void CmdListFirst()
    {
        m_directory = EnumerateFolder(GetAbsoluteFolderPath());

        m_directory_index = 0;

        StoreDirectoryBlock();

        ResetInputBuffer();
    }

    /// <summary>
    /// Command: list next directory entry.
    /// </summary>
    private void CmdListNext()
    {
        m_directory_index++;

        StoreDirectoryBlock();

        ResetInputBuffer();
    }

    /// <summary>
    /// Command: get the directory entry of a file.
    /// </summary>
    private void CmdFileInfo()
    {
        SetStatus(STATUS.WAITING_FOR_INPUT);

        if (m_input_pos < 1 || m_input_buffer[m_input_pos - 1] != 0)
        {
            return;
        }

        string path = GetParameterAbsoluteFilePath();
        ExpansionFileSystemEntry? entry = FindEntry(path);
        if (entry is null)
        {
            SetStatus(STATUS.FILE_NOT_FOUND);
        }
        else
        {
            StoreDirectoryEntry(entry);
        }

        ResetInputBuffer();
    }

    /// <summary>
    /// Command: change directory.
    /// </summary>
    private void CmdChDir()
    {
        SetStatus(STATUS.WAITING_FOR_INPUT);

        if (m_input_pos < 1)
        {
            return;
        }

        // check end of directory name
        if (m_input_buffer[m_input_pos - 1] == 0)
        {
            SetStatus(STATUS.DATA_NOT_READY_YET); // no use in this case but looks fancy

            string path = GetParameterAbsoluteFilePath();

            if (path.StartsWith(m_parent.FilesystemFolder) && m_parent.FileSystem.DirectoryExists(path))
            {
                m_current_dir = "/" + GetCardPath(GetParameter());

                SetStatus(STATUS.CHDIR_OK);
            }
            else
            {
                SetStatus(STATUS.CHDIR_FAILED);
            }

            ResetInputBuffer();
        }
    }

    /// <summary>
    /// Command: create directory.
    /// </summary>
    private void CmdMkDir()
    {
        SetStatus(STATUS.WAITING_FOR_INPUT);

        if (m_input_pos < 1)
        {
            return;
        }

        // check end of directory name
        if (m_input_buffer[m_input_pos - 1] == 0)
        {
            SetStatus(STATUS.DATA_NOT_READY_YET);

            string path = GetParameterAbsoluteFilePath();

            if (m_parent.FileSystem.DirectoryExists(path))
            {
                SetStatus(STATUS.MKDIR_FAILED);
            }
            else
            {
                try
                {
                    m_current_changed_file = path;
                    m_parent.FileSystem.CreateDirectory(path);
                    SetStatus(STATUS.MKDIR_OK);
                    m_current_changed_file = null;
                }
                catch
                {
                    SetStatus(STATUS.MKDIR_FAILED);
                }
            }

            ResetInputBuffer();
        }
    }

    /// <summary>
    /// Command: remove directory.
    /// </summary>
    private void CmdRmDir()
    {
        SetStatus(STATUS.WAITING_FOR_INPUT);

        if (m_input_pos < 1)
        {
            return;
        }

        // check end of directory name
        if (m_input_buffer[m_input_pos - 1] == 0)
        {
            SetStatus(STATUS.DATA_NOT_READY_YET);

            string path = GetParameterAbsoluteFilePath();

            if (!m_parent.FileSystem.DirectoryExists(path))
            {
                SetStatus(STATUS.RMDIR_FAILED);
            }
            else
            {
                try
                {
                    m_current_changed_file = path;
                    m_parent.FileSystem.DeleteDirectory(path);
                    SetStatus(STATUS.RMDIR_OK);
                    m_current_changed_file = null;
                }
                catch
                {
                    SetStatus(STATUS.RMDIR_FAILED);
                }
            }

            ResetInputBuffer();
        }
    }

    /// <summary>
    /// Command: delete file.
    /// </summary>
    private void CmdDelete()
    {
        SetStatus(STATUS.WAITING_FOR_INPUT);

        if (m_input_pos < 1)
        {
            return;
        }

        // check end of directory name
        if (m_input_buffer[m_input_pos - 1] == 0)
        {
            SetStatus(STATUS.DATA_NOT_READY_YET);

            string path = GetParameterAbsoluteFilePath();

            if (!m_parent.FileSystem.FileExists(path))
            {
                SetStatus(STATUS.DELETE_FAILED);
            }
            else
            {
                try
                {
                    m_current_changed_file = path;
                    m_parent.FileSystem.DeleteFile(path);
                    SetStatus(STATUS.DELETE_OK);
                    m_current_changed_file = null;
                }
                catch
                {
                    SetStatus(STATUS.DELETE_FAILED);
                }
            }

            ResetInputBuffer();
        }
    }

    #endregion

    #region · Helper functions ·

    public void FileSystemChanged(string in_changed_file)
    {
        // skip currently handled file
        if (!string.IsNullOrEmpty(m_current_changed_file) && string.Compare(m_current_changed_file, in_changed_file) == 0)
        {
            return;
        }

        m_file_system_changed = true;
    }

    private void ResetInputBuffer()
    {
        m_input_pos = -1;
    }

    private void ResetOutputBuffer()
    {
        m_output_length = 0;
        m_output_pos = 0;
    }

    private void SendOutputBuffer(STATUS in_status)
    {
        m_status = in_status;
        m_output_length = m_output_pos;
        m_output_pos = -1;
    }

    private void SetStatus(STATUS in_status)
    {
        m_status = in_status;
    }

    private void StoreByte(byte in_byte)
    {
        if (m_output_pos < BufferLength)
        {
            m_output_buffer[m_output_pos++] = in_byte;
        }
    }

    private bool FilesystemIsReady()
    {
        return m_parent.FileSystem.DirectoryExists(m_parent.FilesystemFolder);
    }

    private string GetParameter()
    {
        return Encoding.ASCII.GetString(m_input_buffer, 0, m_input_pos - 1);
    }

    private string GetParameterAbsoluteFilePath()
    {
        return GetAbsoluteFilePath(GetParameter());
    }

    /// <summary>
    /// Resolves a TVC path (absolute "/..." or relative to the current directory) into a host path.
    /// </summary>
    private string GetAbsoluteFilePath(string in_path)
    {
        return GetHostPath(GetCardPath(in_path));
    }

    /// <summary>
    /// Resolves a TVC path into one from the root of the card, without "/" at its beginning.
    /// </summary>
    private string GetCardPath(string in_path)
    {
        string current_path;

        // start path from root
        if (in_path.StartsWith("/"))
        {
            current_path = string.Empty;
            in_path = in_path.Remove(0, 1);
        }
        else
        {
            current_path = m_current_dir;
            if (current_path.StartsWith("/"))
            {
                current_path = current_path.Remove(0, 1);
            }

            if (current_path.Length != 0 && !current_path.EndsWith("/"))
            {
                current_path += '/';
            }
        }

        string[] path_elements = in_path.Split('/');
        for (int i = 0; i < path_elements.Length; i++)
        {
            if (path_elements[i] == ".")
            {
                continue;
            }

            if (path_elements[i] == "..")
            {
                int index = -1;

                if (current_path.Length > 1)
                {
                    index = current_path.LastIndexOf('/', current_path.Length - 2);
                }

                current_path = index == -1 ? string.Empty : current_path.Remove(index, current_path.Length - index);

                continue;
            }

            if (!string.IsNullOrEmpty(current_path) && !current_path.EndsWith("/"))
            {
                current_path += '/';
            }

            current_path += path_elements[i];
        }

        return current_path;
    }

    private string GetAbsoluteFolderPath()
    {
        return GetHostPath(m_current_dir);
    }

    /// <summary>
    /// Converts a path from the root of the card into a host path. The TVC knows long names by their short ones.
    /// </summary>
    private string GetHostPath(string in_card_path)
    {
        string path = m_parent.FilesystemFolder;
        foreach (string name in in_card_path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path = FindEntry(Path.Combine(path, name))?.FullPath ?? Path.Combine(path, name);
        }

        return path;
    }

    /// <summary>
    /// Finds a file or directory by its real or its short name.
    /// </summary>
    private ExpansionFileSystemEntry? FindEntry(string in_path)
    {
        string? folder = Path.GetDirectoryName(in_path);
        if (folder is null || !m_parent.FileSystem.DirectoryExists(folder))
        {
            return null;
        }

        string name = Path.GetFileName(in_path);
        IReadOnlyList<ExpansionFileSystemEntry> entries = EnumerateFolder(folder);

        return entries.FirstOrDefault(entry => name.Equals(Path.GetFileName(entry.FullPath), StringComparison.OrdinalIgnoreCase))
            ?? entries.FirstOrDefault(entry => name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase));
    }

    private string GetShortName(string in_path)
    {
        return FindEntry(in_path)?.Name ?? Path.GetFileName(in_path);
    }

    /// <summary>
    /// Lists a host folder with the short names that the TVC sees.
    /// </summary>
    private IReadOnlyList<ExpansionFileSystemEntry> EnumerateFolder(string in_path)
    {
        IReadOnlyList<ExpansionFileSystemEntry> entries = m_parent.FileSystem.EnumerateEntries(in_path);
        string[] short_names = ShortFilenameHelper.ToShortNames(entries.Select(entry => entry.Name).ToArray());

        return entries.Select((entry, i) => entry with { Name = short_names[i] }).ToArray();
    }

    private void StoreDirectoryBlock()
    {
        if (m_directory != null && m_directory_index < m_directory.Count)
        {
            StoreDirectoryEntry(m_directory[m_directory_index]);
        }
        else
        {
            m_directory = null;
            ResetOutputBuffer();
            ResetInputBuffer();
            SetStatus(STATUS.END_OF_LIST);
        }
    }

    private void StoreDirectoryEntry(ExpansionFileSystemEntry in_entry)
    {
        ResetOutputBuffer();

        StoreByte((byte)STATUS.OK);

        // store name
        foreach (char c in in_entry.Name.PadRight(12)[..12])
        {
            StoreByte((byte)char.ToUpper(c));
        }

        // store type
        StoreByte((byte)(in_entry.IsDirectory ? FILETYPE.DIRECTORY : FILETYPE.PLAINFILE));

        // store length, without the header of a CAS file
        long length = in_entry.IsDirectory ? 0 : in_entry.Length;
        if (!in_entry.IsDirectory && string.Compare(Path.GetExtension(in_entry.Name), ".CAS", true) == 0)
        {
            length = Math.Max(0, length - 128);
        }

        StoreByte((byte)(length & 0xff));
        StoreByte((byte)((length >> 8) & 0xff));
        StoreByte((byte)((length >> 16) & 0xff));
        StoreByte((byte)((length >> 24) & 0xff));

        SendOutputBuffer(STATUS.OK);
    }

    #endregion
}
