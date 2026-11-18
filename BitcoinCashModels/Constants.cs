namespace BitcoinCash.Models
{
    /// <summary>
    /// Unchanging variables used in multiple places
    /// </summary>
    public class Constants
    {
        /// <summary>
        /// The URL of the BchClient API
        /// </summary>
        public const string ApiUrl = "https://bch-api.com";
        //public const string ApiUrl = "https://localhost:7035";

        /// <summary>
        /// The public BCH address of the developer of this library
        /// </summary>
        public const string DevAddress = "bitcoincash:qp9zhhj6duudrxk8rm5z2z0zgp9sdmg8gcxsuvyvxr";

        /// <summary>
        /// The public token address of the developer of this library
        /// </summary>
        public const string DevTokenAddress = "bitcoincash:zp9zhhj6duudrxk8rm5z2z0zgp9sdmg8gcp60j22es";

        /// <summary>
        /// The number of Satoshis in a single BCH coin
        /// </summary>
        public const int SatoshiMultiplier = 100000000;
    }

    /// <summary>
    /// The token categories (token ids) of well-known fungible CashTokens
    /// </summary>
    public class CashTokens
    {
        /// <summary>A Fifth of Gaming</summary>
        public const string AFifthOfGaming = "4b3cd84a34be48625cd8959eecb98545f755905080ea44f3a3c300f67aa81f8a";

        /// <summary>Cauldron Socks (SOCK)</summary>
        public const string CauldronSocks = "b79bfc8246b5fc4707e7c7dedcb6619ef1ab91f494a790c20b0f4c422ed95b92";

        /// <summary>Furu Tokens (FURU)</summary>
        public const string FuruTokens = "d9ab24ed15a7846cc3d9e004aa5cb976860f13dac1ead05784ee4f4622af96ea";

        /// <summary>LOLLIPOP</summary>
        public const string Lollipop = "bc1faf2615c0b2bdf94036f40f7b3b7bca87f8e515660905b4c454e150ee4f68";

        /// <summary>Minty (MINTY)</summary>
        public const string Minty = "7cb1787c32ad10ffc21bbf543c4514984e1f6593f7a0f9b9487af51a824fc37a";

        /// <summary>Moria USD (MUSD)</summary>
        public const string MoriaUSD = "b38a33f750f84c5c169a6f23cb873e6e79605021585d4f3408789689ed87f366";

        /// <summary>olando (OLA)</summary>
        public const string Olando = "7fa887fd4eac015478b95392c4984721fbe3060223c30b342d43cc06817f07f6";

        /// <summary>ParyonUSD (PUSD)</summary>
        public const string ParyonUSD = "2469acc5afa4b10cb5b5c04afb89c3a3ffd61c5da9c01e26d00951cae2a02544";

        /// <summary>Paytaca LIFT Token (LIFT)</summary>
        public const string PaytacaLiftToken = "5932b2fd4915d6a75d3ec53282cd49118149a2176ee67ed68b1111ff0786f7fc";

        /// <summary>RES (RES)</summary>
        public const string RES = "5e4a058f6593be30090ce6e03282ab0a85ad393275f246c2fb34fae15da017da";

        /// <summary>STORE OF VALUE (SOV)</summary>
        public const string StoreOfValue = "3f3a3250babfd578b7d4fc90defb11475c0c9dca9e1e9739af15321da89e43e7";
    }
}
