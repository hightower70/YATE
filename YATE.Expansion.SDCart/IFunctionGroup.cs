namespace YATE.Expansion.SDCart;

internal interface IFunctionGroup
{
    byte CoProcessorRead();
    void CoProcessorWrite(byte data);
}
