using System.Runtime.InteropServices;
using System.Text;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Serial;
using YATE.Core.Emulation.States;
using YATE.Core.Platform;
using YATE.Expansion.GameCard;
using YATE.Expansion.HBE;
using YATE.Expansion.HBF;
using YATE.Expansion.HBS;
using YATE.Expansion.HBU;
using YATE.Expansion.Mux8;
using YATE.Expansion.NanoSD;
using YATE.Expansion.SAA1099;
using YATE.Expansion.SDCart;
using YATE.Expansion.SDDual;
using YATE.Expansion.SID;
using YATE.Expansion.TwoDfx;
using YATE.Expansion.SoundMagic;
using YATE.Expansion.SoundQuartet;
using YATE.Expansion.TVC256k;
using Xunit;

namespace YATE.Tests;

/// <summary>Saved states and going back in time with the expansion cards, while a program uses them.</summary>
public sealed class CardStateTests
{
    private const int Slot = 1;

    // Values for port 02h.
    private const byte CardInPage3 = 0xf0;
    private const byte CartridgeInPage3 = 0x30;
    private const byte RamInPage3 = 0xb0;

    // The coprocessor of the SDCart is reached by reading these.
    private const int SdCartRead = 0xe000;
    private const int SdCartWrite = 0xe800;
    private const int SdCartStart = 0xf800;

    public static TheoryData<string> Cards => new(
        "SAA1099", "SoundQuartet", "SoundMagic", "GameCard", "GameCard with mice", "HBE", "HBF", "HBS", "HBU", "Mux8",
        "SDCart", "SDCart directory", "SDDual", "SID", "2dfx", "NanoSD", "TVC256k", "TVC256k with mouse", "TVC256k files", "TVC256k disk image");

    [Theory]
    [MemberData(nameof(Cards))]
    public void Loading_a_state_repeats_the_run_exactly(string card)
    {
        using var machine = new Machine(card);
        machine.Run(steps: 20);
        for (int i = 0; i < 1234; i++)
        {
            machine.Session.StepInto();
        }

        byte[] state = machine.Session.SaveState();
        string values = Values(machine.Session.Core);
        using FolderFiles busyFolder = machine.Files.Copy();
        using FolderFiles freshFolder = machine.Files.Copy();
        using var busy = new Machine(card, busyFolder);
        using var fresh = new Machine(card, freshFolder);
        busy.Session.RunFrames(3);
        busy.Session.LoadState(state);
        fresh.Session.LoadState(state);

        Assert.Equal(values, Values(busy.Session.Core));
        Assert.Equal(values, Values(fresh.Session.Core));
        string next = RunOn(machine);
        string nextOfFresh = RunOn(fresh);
        if (!machine.HasMice) // what the mouse of the other machine does is not in the state
        {
            Assert.Equal(next, nextOfFresh);
            Assert.Equal(machine.Files.ContentsHash, freshFolder.ContentsHash);
        }

        machine.CheckProgram();

        static string RunOn(Machine machine)
        {
            machine.Audio.Clear();
            machine.Joystick.Pressed = true;
            machine.Session.RunFrames(25);

            return $"{Values(machine.Session.Core)} {TvcTestMachine.Hash<short>(CollectionsMarshal.AsSpan(machine.Audio))} " +
                TvcTestMachine.Hash<int>(machine.Session.Core.RenderFrame().Int32Pixels);
        }
    }

    /// <summary>Format 1 did not have the sound that is still to come.</summary>
    [Theory]
    [MemberData(nameof(Cards))]
    public void States_of_the_first_format_can_be_loaded(string card)
    {
        using var machine = new Machine(card);
        machine.Run(steps: 10);
        PortableTvcCore core = machine.Session.Core;
        StateArchive saved = StateArchive.ForSaving(format: 1);
        core.SyncState(saved);
        ulong clock = core.TotalTStates;
        machine.Session.RunFrames(5);

        StateArchive loaded = StateArchive.ForLoading(saved.ToArray(), format: 1);
        core.SyncState(loaded);
        Assert.True(loaded.IsAtEnd);

        Assert.Equal(clock, core.TotalTStates);
        machine.Session.RunFrames(5);
    }

    [Theory]
    [MemberData(nameof(Cards))]
    public void Any_moment_can_be_reached_again(string card)
    {
        using var machine = new Machine(card);
        EmulatorSession session = machine.Session;
        List<(ulong Clock, string Values)> moments = machine.Run(steps: 40);
        machine.CheckProgram();
        string contents = machine.Files.ContentsHash;
        int uses = machine.Files.Uses;

        foreach ((ulong clock, string values) in moments.OrderBy(moment => moment.Values)) // in any order
        {
            session.GoTo(clock);
            Assert.Equal(clock, session.History.Position);
            Assert.Equal(values, Values(session.Core));
        }

        Assert.Equal(contents, machine.Files.ContentsHash);
        Assert.Equal(uses, machine.Files.Uses);

        // The machine runs on from the past, with the files as they are now, and this new way can be repeated as well.
        session.GoTo(moments[10].Clock);
        List<(ulong Clock, string Values)> newMoments = machine.Run(steps: 10);
        foreach ((ulong clock, string values) in newMoments.Concat(moments.Take(10)).OrderBy(moment => moment.Values))
        {
            session.GoTo(clock);
            Assert.Equal(values, Values(session.Core));
        }
    }

    [Theory]
    [InlineData("HBF")]
    [InlineData("SDCart")]
    [InlineData("NanoSD")]
    [InlineData("TVC256k")]
    public void Writing_again_after_going_back_gives_the_same_file(string card)
    {
        const int Blocks = 20;
        using var folder = new FolderFiles();
        CardProgram program;
        string file = "OUT.DAT";
        switch (card)
        {
            case "HBF":
                file = "disk.img";
                File.WriteAllBytes(folder[file], new byte[737280]);
                program = new CardProgram(Slot, CardInPage3);
                program.Out(8, 0).Out(4, 0x71).Out(1, 0).Out(2, 1).Out(0, 0xb0); // all sectors of track 0
                program.WriteBlocks(4, 0x80, 3, 18).WaitFor(4, 0x01).In(0);
                break;

            case "SDCart":
                program = new CardProgram(0, CartridgeInPage3);
                SdCartCommand(program, 0x05, Name(file)).ReadPort(SdCartRead, 5);
                for (byte i = 0; i < Blocks; i++)
                {
                    SdCartCommand(program, 0x07, 3, i, 2, 3).Wait(20);
                }

                SdCartCommand(program, 0x08);
                break;

            case "NanoSD":
                program = new CardProgram(Slot, CardInPage3);
                program.Out(0, [10, .. Name(file), 0]);
                for (byte i = 0; i < Blocks; i++)
                {
                    program.Out(0, 11, 3, i, 2, 3).Wait(20);
                }

                program.Out(0, 12);
                break;

            default:
                program = new CardProgram(Slot, RamInPage3);
                Tvc256kStart(program);
                Tvc256kFunction(program, 0x81, [0x0a, 1, .. Name(file)]).Copy(0x8000, 0x8100, 4);
                for (byte i = 0; i < Blocks; i++)
                {
                    Tvc256kFunction(program, 0x84, [0, 0, 0, 0, 3, 0, i, 2, 3], keepHandle: true).Wait(20);
                }

                Tvc256kFunction(program, 0x82, [], keepHandle: true);
                break;
        }

        using var machine = new Machine(card, folder, program.End());
        EmulatorSession session = machine.Session;
        session.RunFrames(70);
        byte[] expected = folder.Contents[file];
        ulong end = session.History.End;

        Assert.Contains(expected, value => value == Blocks - 1);
        for (int i = 6; i > 0; i--)
        {
            session.GoTo(end * (ulong)i / 20);
            session.RunFrames(3);
            session.GoTo(session.History.Position / 2);
            session.RunFrames(80);
            Assert.Equal(expected, folder.Contents[file]);
        }
    }

    [Fact]
    public void A_state_for_a_card_in_another_slot_is_refused()
    {
        var core = new PortableTvcCore();
        core.Expansions.SetInstalledExpansions([new HbeExpansion(0)]);
        byte[] state = MachineStateFile.Save(core);
        var other = new PortableTvcCore();
        other.Expansions.SetInstalledExpansions([new HbeExpansion(1)]);

        Assert.Contains("slot", Assert.Throws<InvalidDataException>(() => MachineStateFile.Load(other, state)).Message);
    }

    /// <summary>Everything that changes in a machine, as a hash.</summary>
    private static string Values(PortableTvcCore core)
    {
        StateArchive archive = StateArchive.ForSaving();
        core.SyncState(archive);

        return TvcTestMachine.Hash<byte>(archive.ToArray());
    }

    private static byte[] Name(string name) => [(byte)name.Length, .. Encoding.ASCII.GetBytes(name)];

    /// <summary>A program that keeps a card busy with everything it can do.</summary>
    private static void SdCommand(CardProgram program, byte command, byte high, byte middle, byte crc)
    {
        foreach (byte value in new byte[] { 0xff, command, 0x00, high, middle, 0x00, crc })
        {
            program.Write(0xfc00, value);
        }
    }

    private static byte[] WriteProgram(string card)
    {
        var program = new CardProgram(Slot, CardInPage3);
        switch (card)
        {
            case "SAA1099":
                program = new CardProgram(14, CardInPage3); // the chip is at FEh and FFh
                Saa(0x1c, 0x01);
                Saa(0x14, 0x3f);
                Saa(0x15, 0x02);
                Saa(0x16, 0x21);
                Saa(0x10, 0x43);
                Saa(0x18, 0x8a);
                program.Loop();
                Saa(0x00, 0x7f);
                Saa(0x01, 0x5a);
                Saa(0x02, 0xf8);
                program.Out(15, 0x08).OutRound(14).Out(15, 0x0a).Out(14, 0x51).Wait(7);
                break;

            case "SID":
                program = new CardProgram(13, CardInPage3); // the chip is at E0h
                program.Out(0x05, 0x22).Out(0x06, 0xa8).Out(0x02, 0x00).Out(0x03, 0x08).Out(0x15, 0x03).Out(0x16, 0x40);
                program.Out(0x17, 0xf1).Out(0x18, 0x1f).Out(0x0e, 0x45).Out(0x0f, 0x23).Out(0x12, 0x81).Loop();
                program.OutRound(0x00).Out(0x01, 0x18).Out(0x04, 0x41).In(0x1b, 3).Wait(9).In(0x1c).In(0x19).Out(0x04, 0x40).Wait(5);
                break;

            case "2dfx":
                program = new CardProgram(14, CardInPage3); // the ports are F8h and F9h
                program.Out(8, 0x50).Out(9, 1).Out(8, 0x80).Out(9, 0x00, 0x10, 0x00, 0x00, 0x01);
                for (int i = 0; i < 256; i++)
                {
                    program.Out(9, (byte)(i | 0x11));
                }

                program.Loop();
                for (byte sprite = 0; sprite < 2; sprite++)
                {
                    program.Out(8, sprite).Out(9, 0xc0).OutRound(9).Out(9, 100, 0x00, 0x10, 0x00, 0x00, 16, 16);
                }

                program.Out(8, 0x67).OutRound(9).Out(9, 0x01, 20, 120, 40, 30).Out(8, 0x54).Out(9, 0, 90).In(8, 2).Out(8, 0x58);
                break;

            case "SDDual":
                program = new CardProgram(0, CartridgeInPage3);
                program.Write(0xfc01, 0x80);
                SdCommand(program, 0x40, 0, 0, 0x95);
                for (int i = 0; i < 2; i++)
                {
                    SdCommand(program, 0x77, 0, 0, 0xff);
                    SdCommand(program, 0x69, 0, 0, 0xff);
                }

                program.Loop();
                SdCommand(program, 0x51, 0, 40, 0xff); // read block 20
                program.Write(0xfc03, 0x80).ReadPort(0xfc00, 80).Write(0xfc03, 0x00).Touch(0xfc01).Write(0xfc01, 0x00, 0x20).Write(0xfc01, 0x80);
                SdCommand(program, 0x58, 0, 80, 0xff); // write block 40
                program.Write(0xfc00, 0xff).Write(0xfc00, 0xfe).WriteRound(0xfc00);
                for (int i = 0; i < 513; i++)
                {
                    program.Write(0xfc00, (byte)i);
                }

                program.Write(0xfc00, 0xff).Read(0xfc00, 2).WriteRound(0xe123).Read(0xe123, 1);
                break;

            case "SoundQuartet":
                program.Out(3, 0x80).Out(7, 0x80).Out(0, 0x20).Out(1, 0x33).Loop();
                program.OutRound(2).Out(4, 0x51).Out(5, 0xfa).OutRound(6).Wait(9);
                break;

            case "SoundMagic":
                foreach ((byte register, byte value) in new (byte, byte)[]
                    { (0x20, 0x01), (0x40, 0x10), (0x60, 0xf0), (0x80, 0x77), (0x23, 0x01), (0x43, 0x00), (0x63, 0xf0), (0x83, 0x77), (0xa0, 0x98), (0xbd, 0xe0) })
                {
                    program.Out(4, register).Out(5, value);
                }

                program.Out(3, 0x1c).Out(2, 1).Out(3, 0x14).Out(2, 1).Out(3, 0).Out(2, 0xff).Loop();
                program.Out(0, 0x8e, 0x0f, 0x90, 0xe5, 0xf3).Out(3, 8).OutRound(2).Out(4, 0xb0).Out(5, 0x31).Wait(9);
                program.Out(4, 0xb0).Out(5, 0x11).OutRound(6).Read(0xc000, 8);
                break;

            case "GameCard" or "GameCard with mice":
                program.Loop().Out(15, 0x0b).Out(0, 0x8e, 0x0f, 0x90, 0xa5).OutRound(0).Out(0, 0xb3, 0xe4, 0xf2);
                program.In(2).In(3).Wait(5).In(2).In(3).Read(0xc000, 8);
                break;

            case "HBE":
                program.Out(3, 0x80).Out(7, 0x80).Loop();
                program.Out(0, 0x12).In(0).Out(1, 0x34).In(1).OutRound(2).In(2).OutRound(4).In(4).In(6);
                break;

            case "HBF":
                // Restores, seeks track 1, reads its sector 2, writes its sector 3, and reads its address.
                program.Out(8, 0).Out(4, 0x71).Loop().Out(0, 0x08).WaitFor(4, 0x01).In(0);
                program.Out(3, 1).Out(0, 0x18).WaitFor(4, 0x01).In(0).In(1);
                program.Out(2, 2).Out(0, 0x80).ReadBlocks(4, 0x80, 3, 0x7800, 2).WaitFor(4, 0x01).In(0);
                program.Out(2, 3).Out(0, 0xa0).WriteBlocks(4, 0x80, 3, 2).WaitFor(4, 0x01).In(0);
                program.Out(0, 0xc0).WaitFor(4, 0x80).In(3).WaitFor(4, 0x80).In(3).WaitFor(4, 0x01).In(0);
                program.Out(8, 0x10).WriteRound(0xd123).Read(0xd123, 1).Read(0xc000, 8);
                break;

            case "Mux8":
                // The pitch is outside the card's ports. Each round receives from another line and sends to others.
                program.Out(4 - 16 * (Slot + 1), 0xfc).Out(5 - 16 * (Slot + 1), 0x0f).Out(1, 0x4e, 0x27).Loop();
                program.OutRound(4).OutRound(8).OutRound(0).In(1).Wait(5).In(0).In(1).Wait(5).In(0).In(1);
                break;

            case "HBU":
                program.Out(3, 0x8a, 0x01).Loop();
                program.OutRound(0).In(0).Out(3, 0x03, 0x00).In(2).Out(3, 0x01, 0x02).In(2).In(1).In(4).In(8);
                break;

            case "HBS":
                program.Out(1, 0x4e, 0x27).Loop().In(1).In(0, 40).In(1).Wait(5);
                break;

            case "SDCart":
                program = new CardProgram(0, CartridgeInPage3);
                SdCartCommand(program, 0x05, Name("OUT.DAT")).ReadPort(SdCartRead, 5);
                SdCartCommand(program, 0x01, Name("A.DAT")).ReadPort(SdCartRead, 7).Loop();
                SdCartCommand(program, 0x03, 30).ReadPort(SdCartRead, 31);
                SdCartCommand(program, 0x02).ReadPort(SdCartRead, 2);
                SdCartCommand(program, 0x06).TouchRound(SdCartWrite).ReadPort(SdCartRead, 1);
                SdCartCommand(program, 0x07, 3, 1, 2).TouchRound(SdCartWrite).ReadPort(SdCartRead, 1).Wait(3);
                break;

            case "SDCart directory":
                program = new CardProgram(0, CartridgeInPage3).Loop();
                SdCartCommand(program, 0x01, Name("+")).ReadPort(SdCartRead, 3);
                for (int i = 0; i < 160; i++)
                {
                    SdCartCommand(program, 0x02).Touch(SdCartRead).ReadPort(SdCartRead, 1);
                }

                SdCartCommand(program, 0x04).ReadPort(SdCartRead, 1);
                break;

            case "NanoSD":
                program.Out(0, [10, .. Name("OUT.DAT"), 0]).In(0);
                program.Out(0, [0, .. Encoding.ASCII.GetBytes("A.DAT"), 0]).In(0, 12).Loop();
                program.Out(0, 5).In(0, 34).Out(0, 3).In(0, 20).Out(0, 4).In(0, 20).Out(0, 4).In(0, 20);
                program.Out(0, 11, 3, 1).OutRound(0).Out(0, 2).In(0).Out(0, 9).In(0).Read(0xc000, 8);
                program.Out(0, 8).In(0).Read(0xc000, 8).Out(0, 14, 1).OutRound(0).Out(0, 13, 1).In(0, 3).Wait(5);
                break;

            case "TVC256k" or "TVC256k with mouse":
                program = new CardProgram(Slot, RamInPage3);
                Tvc256kStart(program);
                Registers(0xe0, 0x00, 0x20, 0x00, 0x08, 0x21, 0x22, 0xf0); // a voice of the SID
                Registers(0xf7, 0x11, 0x1f); // through its filter
                Registers(0x40, 1, 2, 3);
                Registers(0x70, 1, 1, 1);
                Registers(0x9e, 1);
                Registers(0xa0, 3);
                program.Loop();
                Registers(0x00, 60, 0, 64, 0);
                Registers(0x20, 80, 0, 84, 0);
                program.Out(0, 0x04).OutRound(1).Out(0, 0x22).OutRound(1).Out(0, 0xe1).OutRound(1);
                program.Out(0, 0xd1).In(1, 3).Out(0, 0x96).In(1, 4).Out(0, 0xa8).In(1).Out(0, 0xfb).In(1, 2);
                Tvc256kFunction(program, 22, [5]);
                Tvc256kFunction(program, 25, [1, 0, 1, 0, 100, 0, 90, 0]);
                Tvc256kFunction(program, 10, [3, 4]);
                Tvc256kFunction(program, 3, [0x5a]);
                program.Out(0, 0xb2).OutRound(1).WriteRound(0x9000).Read(0x9000, 1).Out(0, 0xb0).Out(1, 2); // a page of the PSRAM
                program.Wait(3);
                break;

            case "TVC256k files":
                program = new CardProgram(Slot, RamInPage3);
                Tvc256kStart(program);
                Tvc256kFunction(program, 0x81, [0x0a, 1, .. Name("OUT.DAT")]).Copy(0x8000, 0x8200, 4);
                Tvc256kFunction(program, 0x81, [0x01, 0, .. Name("A.DAT")]).Copy(0x8000, 0x8300, 4).Loop();
                Tvc256kFunction(program.Copy(0x8300, 0x8100, 4), 0x83, [0, 0, 0, 0, 40, 0], keepHandle: true).Read(0x8004, 42);
                Tvc256kFunction(program.Copy(0x8200, 0x8100, 4), 0x84, [0, 0, 0, 0, 3, 0, 1, 2, 3], keepHandle: true).Read(0x8004, 2);
                Tvc256kFunction(program, 0x85, Name("/")).Copy(0x8000, 0x8400, 4);
                for (int i = 0; i < 3; i++)
                {
                    Tvc256kFunction(program.Copy(0x8400, 0x8100, 4), 0x87, [], keepHandle: true).Read(0x8004, 12); // the entry overwrites 8100h
                }

                Tvc256kFunction(program.Copy(0x8400, 0x8100, 4), 0x86, [], keepHandle: true).Wait(3);
                break;

            case "TVC256k disk image":
                program = new CardProgram(Slot, RamInPage3);
                Tvc256kStart(program);
                Tvc256kFunction(program, 34, [0, 1]).Loop();
                Registers(0xc5, 0);
                Tvc256kFunction(program, 0x92, Name("disk.img"));
                WriteAndReadBack(1, "P.DAT", "In PSRAM");
                WriteAndReadBack(3, "D.DAT", "On a disk");
                Tvc256kFunction(program, 0x93, []).Wait(3);
                break;

            default:
                throw new ArgumentException($"There is no program for the '{card}'.", nameof(card));
        }

        return program.End();

        void Saa(byte register, byte value) => program.Out(15, register).Out(14, value);

        void Registers(byte first, params byte[] values) => program.Out(0, first).Out(1, values);

        void WriteAndReadBack(byte drive, string name, string text)
        {
            Registers(0xc5, drive);
            Tvc256kFunction(program, 0x81, [0x0a, 1, .. Name(name)]).Copy(0x8000, 0x8100, 4);
            Tvc256kFunction(program, 0x84, [0, 0, 0, 0, (byte)text.Length, 0, .. Encoding.ASCII.GetBytes(text)], keepHandle: true).Wait(9);
            Tvc256kFunction(program, 0x82, [], keepHandle: true);
            Tvc256kFunction(program, 0x81, [0x01, 0, .. Name(name)]).Copy(0x8000, 0x8100, 4);
            Tvc256kFunction(program, 0x83, [0, 0, 0, 0, 40, 0], keepHandle: true).Read(0x8004, 12).Wait(9);
            Tvc256kFunction(program, 0x82, [], keepHandle: true);
        }
    }

    private static CardProgram SdCartCommand(CardProgram program, byte function, params byte[] parameters)
    {
        program.Touch(SdCartStart).Touch(SdCartWrite | function);
        foreach (byte parameter in parameters)
        {
            program.Touch(SdCartWrite | parameter);
        }

        return program;
    }

    /// <summary>A page of the card's RAM comes to 8000h, where the functions get their parameters.</summary>
    private static void Tvc256kStart(CardProgram program) => program.Out(2, 1).Out(0, 0xb0).Out(1, 2).Out(0, 0xc1).Out(1, 0);

    /// <param name="keepHandle">The first four parameters are those at 8100h.</param>
    private static CardProgram Tvc256kFunction(CardProgram program, byte function, byte[] parameters, bool keepHandle = false)
    {
        program.Write(0x8000, parameters);
        if (keepHandle)
        {
            program.Copy(0x8100, 0x8000, 4);
        }

        return program.Out(0, 0xc0).Out(1, function).Out(0, 0xc2).In(1);
    }

    /// <summary>A machine with a card, files for it, a mouse, a joystick and a program that uses the card.</summary>
    private sealed class Machine : IDisposable
    {
        private readonly string _card;
        private readonly IPortableTvcExpansion _expansion;
        private readonly bool _ownsFiles;
        private int _step;

        public Machine(string card, FolderFiles? files = null, byte[]? program = null)
        {
            _card = card;
            _ownsFiles = files is null;
            Files = files ?? CreateFiles();
            HasMice = card is "GameCard with mice" or "TVC256k with mouse" or "HBS";
            _expansion = Create(card.Split(' ')[0], HasMice);
            Session.Core.Expansions.SetInstalledExpansions([_expansion]);
            for (int i = 0; _ownsFiles && _expansion is Mux8Expansion multiplexer && i < Mux8Expansion.LineCount; i++)
            {
                multiplexer.Lines[i]!.Queue(Enumerable.Repeat((byte)(0x20 + i), 200).ToArray());
            }

            Session.Core.Memory.Load(program ?? WriteProgram(card), CardProgram.Start);
            Session.Core.Cpu.Registers.PC = CardProgram.Start;
            Session.Core.Cpu.Registers.SP = 0x6f00;
            Session.AudioFrameReady += samples => Audio.AddRange(samples);
            Session.History.IsEnabled = true;
        }

        public EmulatorSession Session { get; } = new();
        public FolderFiles Files { get; }
        public FakeJoystick Joystick { get; } = new();
        public bool HasMice { get; }
        public List<short> Audio { get; } = new();

        /// <summary>Runs a few frames per step, with the mouse and the joystick in use, and stops anywhere.</summary>
        public List<(ulong Clock, string Values)> Run(int steps)
        {
            var moments = new List<(ulong, string)>();
            for (int i = 0; i < steps; i++, _step++)
            {
                Joystick.Pressed = _step % 3 == 0;
                if (_expansion is IPortableTvcDisplayMouseInputReceiver mouse)
                {
                    mouse.OnDisplayMouseInput(new PortableTvcDisplayMouseInput(
                        PortableTvcDisplayMouseEventKind.Move, 0, 0, 13 + _step, -7 - _step, 0, PortableTvcDisplayMouseButtons.None));
                    mouse.OnDisplayMouseInput(new PortableTvcDisplayMouseInput(
                        PortableTvcDisplayMouseEventKind.ButtonDown, 0, 0, 0, 0, 0, (PortableTvcDisplayMouseButtons)(_step % 4)));
                }

                Session.RunFrames(3);
                for (int more = 0; more < _step * 37 % 100; more++)
                {
                    Session.StepInto();
                }

                moments.Add((Session.History.Position, Values(Session.Core)));
            }

            return moments;
        }

        /// <summary>Makes sure that the program does with the card what it is meant to do.</summary>
        public void CheckProgram()
        {
            byte[] memory = Session.Core.Memory.Snapshot().ToArray();
            byte[] results = memory[CardProgram.Results..0x7800];
            string text = Encoding.Latin1.GetString(results);
            switch (_card)
            {
                case "SAA1099" or "SoundQuartet" or "SoundMagic" or "SID":
                    Assert.True(Audio.Distinct().Count() > 10);
                    break;

                case "GameCard" or "GameCard with mice":
                    Assert.True(Audio.Distinct().Count() > 10);
                    Assert.NotEqual(0xff, results[0] & results[1] & results[2] & results[3]);
                    break;

                case "HBE":
                    Assert.Equal([0x12, 0x34], results[..2]);
                    break;

                case "HBF":
                    byte[] disk = Files.Contents["disk.img"];
                    int sector = (18 + 1) * 512;
                    Assert.Equal(disk[sector..(sector + 512)], memory[0x7800..0x7a00]);
                    Assert.NotEqual(FolderFiles.CreateDisk(), disk);
                    break;

                case "Mux8":
                    Assert.Contains(results[..5], value => value is >= 0x20 and < 0x28);
                    Assert.All(((Mux8Expansion)_expansion).Lines, line => Assert.NotEqual(0, line!.SentCount));
                    break;

                case "HBU":
                    Assert.Equal([0xe2, 0xe1, 0x00, 0xff, 0xff], results[1..6]);
                    break;

                case "HBS":
                    Assert.Contains(results[..32], value => value is not 0 and not 0xff);
                    break;

                case "2dfx":
                    Assert.Contains((byte)0x3f, results); // the two sprites are in the same place
                    break;

                case "SDDual":
                    byte[] image = Files.Contents["disk.img"];
                    Assert.True(results.AsSpan().IndexOf(image.AsSpan(20 * 512, 60)) >= 0);
                    Assert.Equal([1, 2, 3, 4], image[(40 * 512 + 2)..(40 * 512 + 6)]);
                    break;

                case "SDCart":
                    Assert.Contains("ome text", text);
                    Assert.True(Files.Contents["OUT.DAT"].Length > 10);
                    break;

                case "SDCart directory":
                    Assert.Contains("DISK", text, StringComparison.OrdinalIgnoreCase);
                    break;

                case "NanoSD":
                    Assert.Contains("ome text", text);
                    Assert.Contains("disk.img", text, StringComparison.OrdinalIgnoreCase);
                    Assert.True(Files.Contents["OUT.DAT"].Length > 0);
                    break;

                case "TVC256k" or "TVC256k with mouse":
                    Assert.True(Audio.Distinct().Count() > 10);
                    Assert.Equal(HasMice, results.AsSpan(0, 3).ContainsAnyExcept((byte)0));
                    break;

                case "TVC256k files":
                    Assert.Contains("ome text", text);
                    Assert.Contains("A.DAT", text);
                    Assert.True(Files.Contents["OUT.DAT"].Length > 0);
                    break;

                case "TVC256k disk image":
                    Assert.Contains("In PSRAM", text);
                    Assert.Contains("On a disk", text);
                    Assert.NotEqual(FolderFiles.CreateDisk(), Files.Contents["disk.img"]);
                    break;

                default:
                    Assert.Fail(_card);
                    break;
            }
        }

        public void Dispose()
        {
            Session.Core.Expansions.SetInstalledExpansions([]);
            if (_ownsFiles)
            {
                Files.Dispose();
            }
        }

        private IPortableTvcExpansion Create(string card, bool hasMice)
        {
            switch (card)
            {
                case "SAA1099":
                    return new Saa1099Expansion();

                case "SoundQuartet":
                    return new SoundQuartetExpansion(Slot);

                case "SoundMagic":
                    return new SoundMagicExpansion("", Slot, Files);

                case "GameCard":
                    return new GameCardExpansion(
                        "", Slot, new PortableTvcJoystickSettings { DeviceIndex = 0, FireChannel = HostJoystickChannel.Button1 },
                        new PortableTvcJoystickSettings(),
                        hasMice ? GameCardJoystickInputMode.QuadratureMouse : GameCardJoystickInputMode.Joystick,
                        hasMice ? GameCardJoystickInputMode.JoystickPulseMouse : GameCardJoystickInputMode.Joystick, 1, 1, Joystick, Files);

                case "HBE":
                    return new HbeExpansion(Slot);

                case "HBF":
                    var settings = new HbfCardSettings();
                    settings.Drive1Settings.EmulationMode = 1;
                    settings.Drive1Settings.DiskImageFile = Files["disk.img"];

                    return new HbfExpansion(Slot, settings, Files);

                case "Mux8":
                    return new Mux8Expansion(Slot, [.. Enumerable.Repeat(new Mux8LineSettings(SerialPeerKind.Host, 0), 8)]);

                case "HBU":
                    return new HbuExpansion(Slot);

                case "HBS":
                    return new HbsExpansion(Slot, HbsOperationMode.MousePort, HbsMouseProtocol.Microsoft, "", 1, 1);

                case "SDCart":
                    return new SDCartExpansion(Files.Folder, Files);

                case "SID":
                    return new SidCardExpansion();

                case "2dfx":
                    return new TwoDfxExpansion(2);

                case "SDDual":
                    return new SDDualExpansion(
                        "", [new SdSocketSettings(SdCardMode.ImageFile, Files["disk.img"], false), SdSocketSettings.Empty], Files);

                case "NanoSD":
                    return new NanoSDExpansion(Slot, new NanoSDCardConfig { FilesystemFolder = Files.Folder, MenuStatus = true }, Files);

                default:
                    return new Tvc256kExpansion(
                        Slot, new Tvc256kCardConfig { UsbFolder = Files.Folder, FlashFolder = Files["FLASH"], SidFilter = true }, Files,
                        hasMice ? Tvc256kUsbMode.Mouse : Tvc256kUsbMode.Drive, 0x40);
            }
        }

        private static FolderFiles CreateFiles()
        {
            var files = new FolderFiles();
            File.WriteAllText(files["A.DAT"], string.Concat(Enumerable.Range(0, 2000).Select(i => $"Some text {i} ")));
            File.WriteAllBytes(files["disk.img"], FolderFiles.CreateDisk());
            Directory.CreateDirectory(files["FLASH"]);

            return files;
        }
    }
}
